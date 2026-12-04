# Enumeration comparison

Temporary benchmark branch for PR #33. The baseline is upstream main at `582bf0da2dcac8b0caaad69b54c707f040c2d95c`; the candidate is `44daf015d9011c057a380305639cbb06acf553ab`. Neither implementation is modified.

The identical BenchmarkDotNet project is built in two separate worktrees before measurement. The Ubuntu 24.04 runner uses SDK 10.0.404, runtime 10.0.15, Release and the same GC/JIT settings. The workflow verifies the SDK and measured runtime; it fails rather than silently accepting a different version. BenchmarkDotNet still builds its isolated benchmark executables as part of each invocation.

Cases cover inline integer, reference and boxed keys; 1,000 and 100,000 live entries; and two requested initial capacities. A complete enumeration sums the values to retain observable work. Setup verifies the inputs and is excluded from measurement. BenchmarkDotNet uses its default adaptive throughput job and memory diagnostics.

The same runner executes main/candidate/candidate/main (ABBA), saving separate raw reports and environment snapshots for all four runs. The comparison script requires all 12 cases in each run, normalises units, reports both paired speedups and their geometric mean, and flags high coefficients of variation, inconsistent direction, paired ratios differing by more than 10%, and allocation increases. Quality flags are advisory engineering thresholds, not statistical significance tests. Missing or invalid results fail the workflow.

Hosted hardware is not isolated, and neither CPU frequency nor process priority is forced. No concurrent writer benchmark or new correctness protocol is introduced.
