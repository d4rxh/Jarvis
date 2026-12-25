#!/usr/bin/env bash
# Runs the whole suite and prints only the verdict and any failures.
cd "$(dirname "$0")/tests/Jarvis.Tests" && dotnet test --nologo -v n "$@" 2>&1 | grep -E "error |\[FAIL\]|Failure|Expected|Actual|Exception :|CoreTests.cs\(|Tests.cs\(|Total tests|Passed:|Failed:|^     (Passed|Failed)" | grep -v "Stack Trace" | sort -u | head -${LINES_MAX:-40}
