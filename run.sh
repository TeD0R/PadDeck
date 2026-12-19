#!/bin/sh
# macOS and Linux: builds and starts PadDeck. Options are passed on, e.g. ./run.sh --dry-run
cd "$(dirname "$0")" && exec dotnet run -c Release --project portable/PadDeck.csproj -- "$@"
