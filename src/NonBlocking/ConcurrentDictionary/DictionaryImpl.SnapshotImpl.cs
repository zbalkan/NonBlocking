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

                    TKeyStore nextKstore;
                    object nextV;
                    if (typeof(TKeyStore).IsValueType)
                    {
                        // Inline integer keys are never swept. Read the value first so that
                        // an insertion cannot pair a live value with an unwritten zero key.
                        nextV = Volatile.Read(ref nextEntry.value);
                        if (nextV == null || nextV == TOMBSTONE)
                        {
                            continue;
                        }

                        nextKstore = nextEntry.key;
                    }
                    else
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
                        nextV = Volatile.Read(ref nextEntry.value);
                        if (nextV == null || nextV == TOMBSTONE)
                        {
                            continue;
                        }
                    }

                    _curKey = _table.keyFromEntry(nextKstore);
                    if (nextV is Prime)
                    {
                        // For inline integer keys, distinguish an unwritten zero key from a
                        // real zero key. For reference storage, a retired slot is not a
                        // forwarding entry, even if a delayed writer has claimed its key.
                        if (nextV == TOMBPRIME &&
                            (typeof(TKeyStore).IsValueType
                                ? nextEntry.hash != _table.hash(_curKey)
                                : _table._newTable == null || nextEntry.hash == SPECIAL_HASH_BITS))
                        {
                            continue;
                        }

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
