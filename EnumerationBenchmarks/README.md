# Enumeration comparison

Temporary benchmark branch for PR #33. The baseline is upstream main at `582bf0da2dcac8b0caaad69b54c707f040c2d95c`; the candidate is `44daf015d9011c057a380305639cbb06acf553ab`. Neither implementation is modified.

The workflow runs the identical BenchmarkDotNet project in two separate worktrees, on the same runner, using .NET 10 Release and the same GC/JIT settings. Cases cover inline integer, reference and boxed keys; 1,000 and 100,000 live entries; and two requested initial capacities. A complete enumeration sums the values to retain observable work. Setup verifies the inputs and is excluded from measurement. Each result is time and managed allocation per complete enumeration.

Compare matching methods, Count and CapacityMultiplier in the two CSV reports. Speedup = baseline mean / candidate mean. CI is an initial measurement on shared hardware; repeat on a quiet dedicated host before treating small differences as significant. No concurrent writer benchmark or new correctness protocol is introduced.
