## Summary

<!-- Describe what this PR changes and why. Link any related issues (e.g., Fixes #123). -->

## Type of Change

- [ ] Bug fix (non-breaking change that fixes an issue)
- [ ] New feature / protection shield
- [ ] Refactoring / performance improvement
- [ ] Documentation / DevOps / CI

## Pre-Submission Checklist

- [ ] `dotnet build Hisn.sln -c Release` completes with **0 errors and 0 warnings**
- [ ] `dotnet test Hisn.sln` passes with **100% success rate** (including `Hisn.Architecture.Tests`)
- [ ] Changes strictly adhere to all 10 Iron Architectural Rules in `AGENTS.md` (Zero-Polling, Safe Gateway Exclusivity, Privilege Boundary, Teardown-First, etc.)
- [ ] Any new OS/WFP/Registry enforcement has deterministic rollback implemented in `IWindowsTeardownManager` and was tested in Windows Sandbox or a VM
- [ ] I have read and agree to the Contributor License Agreement (`CLA.md`)
