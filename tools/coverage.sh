#!/usr/bin/env bash
# Runs the tests with coverage and writes coverage/lcov.info for the editor (nvim-coverage).
set -euo pipefail

cd "$(dirname "$0")/.."

# Drop results from earlier runs so they are not merged in.
find . -path '*/TestResults/*.cobertura.xml' -delete

dotnet tool restore >/dev/null
dotnet test --solution AndRod.Solutions.slnx \
  --coverage --coverage-output-format cobertura

dotnet reportgenerator -reports:"**/TestResults/*.cobertura.xml" -targetdir:coverage \
  -reporttypes:"lcov;TextSummary" \
  -assemblyfilters:"+AndRod.Solutions.*;-*.Tests;-*.IntegrationTests"

cat coverage/Summary.txt | head -n 12
echo "Wrote coverage/lcov.info"
