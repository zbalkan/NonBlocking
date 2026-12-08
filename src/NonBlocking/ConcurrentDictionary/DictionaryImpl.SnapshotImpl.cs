// Copyright (c) Vladimir Sadov. All rights reserved.
//
// This file is distributed under the MIT License. See LICENSE.md for details.

#nullable disable

using System.Runtime.CompilerServices;
using System.Threading;

namespace NonBlocking
{
    internal abstract partial class DictionaryImpl<TKey, TKeyStore, TValue>
        : DictionaryImpl<TKey, TValue>
    {
        internal override Snapshot GetSnapshot()
        {
            return new SnapshotImpl(this);
        }

        private class SnapshotImpl : Snapshot
        {
            private readonly DictionaryImpl<TKey, TKeyStore, TValue> _table;

            public SnapshotImpl(DictionaryImpl<TKey, TKeyStore, TValue> dict)
            {
                this._table = dict;

                // linearization point.
                // if table is quiescent and has no copy in progress,
                // we can simply iterate over its table.
                while (_table._newTable != null)
                {
                    // there is a copy in progress, finish it and try again
                    _table.HelpCopy(copy_all: true);
                    this._table = (DictionaryImpl<TKey, TKeyStore, TValue>)this._table._topDict._table;
                }
            }

            public override int Count => _table.Count;

            public override bool MoveNext()
            {
                var entries = this._table._entries;
                while (_idx < entries.Length)
                {
                    ref var nextEntry = ref entries[_idx++];

                    TKeyStore nextKstore = default;
                    if (!typeof(TKeyStore).IsValueType)
                    {
                        // Sweeping retires the value before clearing a reference or boxed key.
                        // A delayed writer can claim that cleared key field, but cannot make
                        // the retired slot live again. Capture the key before reading the value.
                        object key = Volatile.Read(ref Unsafe.As<TKeyStore, object>(ref nextEntry.key));
                        if (key == null)
                        {
                            continue;
                        }

                        nextKstore = Unsafe.As<object, TKeyStore>(ref key);
                    }

                    object nextV = Volatile.Read(ref nextEntry.value);
                    if (nextV == null || nextV == TOMBSTONE)
                    {
                        continue;
                    }

                    if (typeof(TKeyStore).IsValueType)
                    {
                        // Inline integer keys are never swept. Read the value first so that
                        // an insertion cannot pair a live value with an unwritten zero key.
                        nextKstore = nextEntry.key;
                    }

                    _curKey = _table.keyFromEntry(nextKstore);
                    if (nextV is Prime)
                    {
                        // A copy writes TOMBPRIME over a slot with no value, which can be a slot an
                        // insert has claimed by its hash but not yet given a key. Its key then reads
                        // as the empty key: 0 for integer keys, which the lookup below would resolve
                        // to a real key 0 stored elsewhere. The hash is written before the key, so a
                        // key that does not match the slot's hash was never written to this slot.
                        if (nextV == TOMBPRIME &&
                            typeof(TKeyStore).IsValueType &&   // only int/long/nint stores read an unwritten key as a valid key
                            nextEntry.hash != _table.hash(_curKey))
                        {
                            continue;
                        }

                        // Resolve forwarding entries through the lookup; the key may have been removed.
                        nextV = _table.TryGetValue(_curKey);
                        if (nextV == null)
                        {
                            continue;
                        }
                    }

                    _curValue = _table.FromObjectValue(nextV);
                    return true;
                }

                _curKey = default;
                _curValue = default;
                return false;
            }

            public override void Reset()
            {
                _idx = 0;
                _curKey = default;
                _curValue = default;
            }
        }
    }
}
