#!/usr/bin/env bash
set -euo pipefail

cd "$(dirname "$0")"

exec dotnet run --no-launch-profile --project TestProject/TestProject.csproj "$@"
