#!/usr/bin/env bash
# Runs the tests with coverage and writes coverage/lcov.info for the editor (nvim-coverage).
# Lines starting with "==> " name the current step (the editor shows them as progress).
# A failing test still gives a coverage report; the script then exits with the test exit code.
set -euo pipefail

cd "$(dirname "$0")/.."

# Drop results from earlier runs so they are not merged in.
find . -path '*/TestResults/*.cobertura.xml' -delete

echo "==> Restoring tools"
dotnet tool restore >/dev/null

echo "==> Building and running tests"
test_exit=0
dotnet test --solution AndRod.Solutions.slnx \
  --coverage --coverage-output-format cobertura || test_exit=$?

if ! compgen -G "*/*/bin/*/*/TestResults/*.cobertura.xml" >/dev/null; then
  echo "No coverage results were written."
  exit "$((test_exit == 0 ? 1 : test_exit))"
fi

echo "==> Building coverage report"
dotnet reportgenerator -reports:"**/TestResults/*.cobertura.xml" -targetdir:coverage \
  -reporttypes:"lcov;TextSummary" \
  -assemblyfilters:"+AndRod.Solutions.*;-*.Tests;-*.IntegrationTests" >/dev/null

head -n 12 coverage/Summary.txt
echo "Wrote coverage/lcov.info"
exit "$test_exit"
