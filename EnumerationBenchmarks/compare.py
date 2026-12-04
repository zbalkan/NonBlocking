"""Compare the four BenchmarkDotNet console summaries without extra dependencies."""
import math
from pathlib import Path
import re
import sys


def quantity(value, units):
    match = re.fullmatch(r"([\d,.]+)\s*(\S+)", value)
    if not match:
        raise ValueError(f"Unexpected quantity: {value!r}")
    return float(match[1].replace(",", "")) * units[match[2]]


TIME = {"ns": 0.001, "us": 1, "µs": 1, "μs": 1, "ms": 1000, "s": 1_000_000}
BYTES = {"B": 1, "KB": 1024, "MB": 1024**2, "GB": 1024**3}
EXPECTED = {(method, count, capacity)
            for method in ("EnumerateInteger", "EnumerateString", "EnumerateBoxed")
            for count in (1000, 100000) for capacity in (1, 4)}


def read_run(path):
    rows = {}
    columns = None
    for line in path.read_text().splitlines():
        if not line.startswith("|"):
            continue
        fields = [field.strip() for field in line.strip("|").split("|")]
        if fields[0] == "Method":
            columns = fields
        elif fields[0] in {key[0] for key in EXPECTED}:
            row = dict(zip(columns, fields, strict=True))
            key = (row["Method"], int(row["Count"]), int(row["CapacityMultiplier"]))
            mean = quantity(row["Mean"], TIME)
            sd = quantity(row["StdDev"], TIME)
            allocation = 0 if row["Allocated"] == "-" else quantity(row["Allocated"], BYTES)
            if key in rows or not math.isfinite(mean) or mean <= 0 or not math.isfinite(sd):
                raise ValueError(f"Invalid or duplicate measurement in {path}: {key}")
            rows[key] = (mean, 100 * sd / mean, allocation)
    if rows.keys() != EXPECTED:
        raise ValueError(f"Incomplete or unexpected benchmark cases in {path}")
    return rows


def main(root):
    a1, b1, b2, a2 = [read_run(root / run / "console.log") for run in ("A1", "B1", "B2", "A2")]
    print("# Counterbalanced enumeration comparison\n")
    print("A1/B1 is the forward comparison; A2/B2 is the reversed comparison.")
    print("Times are microseconds per enumeration. Speedups are geometric means of the two ratios.\n")
    print("| Method | Count | Capacity | A1 | B1 | B2 | A2 | Speedup 1 | Speedup 2 | Combined | Max CV | Allocation A/B | Quality |")
    print("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|---|")
    ratios = []
    flagged = 0
    for key in sorted(EXPECTED):
        samples = [run[key] for run in (a1, b1, b2, a2)]
        a, b, c, d = [sample[0] for sample in samples]
        first, second = a / b, d / c
        ratio = math.sqrt(first * second)
        cv = max(sample[1] for sample in samples)
        allocations = [sample[2] for sample in samples]
        reasons = []
        if cv > 10:
            reasons.append("repeat: CV >10%")
        elif cv > 5:
            reasons.append("investigate: CV >5%")
        elif cv > 3:
            reasons.append("caution: CV >3%")
        if (first > 1) != (second > 1):
            reasons.append("direction differs")
        if max(first, second) / min(first, second) > 1.10:
            reasons.append("ratios differ >10%")
        if max(allocations[1:3]) > min(allocations[0], allocations[3]):
            reasons.append("allocation increase")
        flagged += bool(reasons)
        ratios.append(ratio)
        alloc = f"{allocations[0]:g}/{allocations[3]:g} vs {allocations[1]:g}/{allocations[2]:g} B"
        method, count, capacity = key
        print(f"| {method} | {count} | {capacity} | {a:.3f} | {b:.3f} | {c:.3f} | {d:.3f} | {first:.3f}x | {second:.3f}x | {ratio:.3f}x | {cv:.2f}% | {alloc} | {'; '.join(reasons) or 'stable'} |")
    print(f"\nGeometric mean speedup: {math.exp(sum(map(math.log, ratios)) / len(ratios)):.3f}x.")
    print(f"Quality flags: {flagged}/{len(EXPECTED)} cases. Flags are diagnostic, not statistical significance tests.")
    print("All 48 measurements are retained; unstable cases are not silently excluded.")


if __name__ == "__main__":
    main(Path(sys.argv[1]))
