#!/usr/bin/env bash
set -euo pipefail

export DOTNET_ROOT="$HOME/.dotnet"
export PATH="$DOTNET_ROOT:$PATH"

if ! command -v dotnet >/dev/null 2>&1 || ! dotnet --list-sdks | grep -Eq '^10\.'; then
  echo "=== INSTALL .NET 10 SDK ==="
  mkdir -p "$DOTNET_ROOT"
  curl -fsSL --retry 3 --retry-delay 2 https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
  bash /tmp/dotnet-install.sh --channel 10.0 --install-dir "$DOTNET_ROOT"
fi

dotnet --version | grep -Eq '^10\.'
dotnet --info

echo "=== RESTORE ==="
dotnet restore NeverfadePos.slnx

echo "=== RELEASE BUILD ==="
dotnet build NeverfadePos.slnx --configuration Release --no-restore

echo "=== API UNIT / APPLICATION TESTS ==="
dotnet test NeverfadePos.Api.Tests/NeverfadePos.Api.Tests.csproj \
  --configuration Release --no-build --logger "console;verbosity=normal"

if command -v docker >/dev/null 2>&1 && docker info >/dev/null 2>&1; then
  echo "=== START EPHEMERAL POSTGRESQL 17 ==="
  docker rm -f neverfade-ci-postgres >/dev/null 2>&1 || true
  docker run -d --name neverfade-ci-postgres \
    -e POSTGRES_USER=postgres -e POSTGRES_PASSWORD=postgres -e POSTGRES_DB=postgres \
    -p 5432:5432 postgres:17
  trap 'docker rm -f neverfade-ci-postgres >/dev/null 2>&1 || true' EXIT
  ready=0
  for attempt in $(seq 1 40); do
    if docker exec neverfade-ci-postgres pg_isready -U postgres -d postgres >/dev/null 2>&1; then
      ready=1
      break
    fi
    sleep 1
  done
  if [ "$ready" -ne 1 ]; then
    docker logs neverfade-ci-postgres
    exit 1
  fi
  export POS_TEST_POSTGRES="Host=127.0.0.1;Port=5432;Database=postgres;Username=postgres;Password=postgres"
  echo "=== POSTGRES PERSISTENCE INTEGRATION TESTS ==="
  dotnet test NeverfadePos.PostgresIntegrationTests/NeverfadePos.PostgresIntegrationTests.csproj \
    --configuration Release --no-build --logger "console;verbosity=normal"
else
  echo "SKIP: PostgreSQL integration tests need a Docker daemon; API tests and Release build still run on hosted Linux."
fi

echo "=== PUBLISH ==="
mkdir -p artifacts
dotnet publish NeverfadePos.Api/NeverfadePos.Api.csproj \
  --configuration Release --no-build --no-restore --output artifacts/backend-publish
test -s artifacts/backend-publish/NeverfadePos.Api.dll
echo "=== NEVERFADE POS BACKEND HOSTED CI PASSED ==="
