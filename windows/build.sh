#!/usr/bin/env bash
# Makes site/Hammo.exe for Windows 10 and 11. Uses the .NET SDK if it is here, and Docker otherwise.
set -e
cd "$(dirname "$0")/.."
make="dotnet build windows/Hammo.csproj -c Release -o /tmp/hammo-out -p:BaseIntermediateOutputPath=/tmp/hammo-obj/ -v quiet -nologo"
if command -v dotnet >/dev/null; then
  $make && cp /tmp/hammo-out/Hammo.exe site/Hammo.exe
else
  docker run --rm -v "$PWD:/src" -w /src mcr.microsoft.com/dotnet/sdk:8.0 sh -c "$make && cp /tmp/hammo-out/Hammo.exe site/ && chown $(id -u):$(id -g) site/Hammo.exe"
fi
ls -lh site/Hammo.exe
