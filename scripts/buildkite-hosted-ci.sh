#!/usr/bin/env bash
set -euo pipefail

if ! command -v docker >/dev/null 2>&1 || ! docker info >/dev/null 2>&1; then
  echo "ERROR: release acceptance requires the hosted PostgreSQL fixture; no VPS fallback."
  exit 1
fi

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
  --configuration Release --no-build --filter 'FullyQualifiedName!~S0RealApiMatrix' --logger "console;verbosity=normal"

echo "=== START EPHEMERAL POSTGRESQL 17 ==="
pg_id=$(docker run -d --rm \
  -e POSTGRES_USER=postgres -e POSTGRES_PASSWORD=ci-postgres-only-not-a-secret -e POSTGRES_DB=postgres \
  -p 127.0.0.1::5432 postgres:17-alpine)
trap 'docker rm -f "$pg_id" >/dev/null 2>&1 || true' EXIT
ready=0
for attempt in $(seq 1 40); do
  if docker exec "$pg_id" pg_isready -U postgres -d postgres >/dev/null 2>&1; then
    ready=1
    break
  fi
  sleep 1
done
if [ "$ready" -ne 1 ]; then
  docker logs "$pg_id"
  exit 1
fi
pg_port=$(docker port "$pg_id" 5432/tcp | sed -n 's/^127\.0\.0\.1://p')
[[ "$pg_port" =~ ^[0-9]+$ ]] && [ "$pg_port" -gt 1024 ] && [ "$pg_port" -ne 5432 ]
export POS_TEST_POSTGRES="Host=127.0.0.1;Port=$pg_port;Database=postgres;Username=postgres;Password=ci-postgres-only-not-a-secret"
echo "=== POSTGRES PERSISTENCE INTEGRATION TESTS ==="
dotnet test NeverfadePos.PostgresIntegrationTests/NeverfadePos.PostgresIntegrationTests.csproj \
  --configuration Release --no-build --logger "console;verbosity=normal"
docker exec "$pg_id" psql -v ON_ERROR_STOP=1 -U postgres -d postgres -c "CREATE ROLE nf_s0_ci LOGIN PASSWORD 'ci-fixture-only-not-a-secret'"
docker exec "$pg_id" psql -v ON_ERROR_STOP=1 -U postgres -d postgres -c "CREATE DATABASE neverfade_s0_ci OWNER nf_s0_ci"
docker exec "$pg_id" psql -v ON_ERROR_STOP=1 -U postgres -d postgres -c "CREATE DATABASE neverfade_migration_ci OWNER nf_s0_ci"
export NF_S0_HOSTED_FIXTURE=1
export NF_S0_TEST_DB="Host=127.0.0.1;Port=$pg_port;Database=neverfade_s0_ci;Username=nf_s0_ci;Password=ci-fixture-only-not-a-secret;Pooling=false;Timeout=5"
mkdir -p artifacts/migrations
export NF_S10_MIGRATION_SQL="$PWD/artifacts/migrations/s2-to-s10.sql"
echo "=== MIGRATION REHEARSAL AND FIVE-MODE REAL API MATRIX ==="
dotnet test NeverfadePos.Api.Tests/NeverfadePos.Api.Tests.csproj \
  --configuration Release --no-build --filter 'FullyQualifiedName~S0RealApiMatrix' --logger "console;verbosity=normal"

test -s "$NF_S10_MIGRATION_SQL"
test -s "$NF_S10_MIGRATION_SQL.history.txt"
echo "=== PUBLISH ==="
mkdir -p artifacts
dotnet publish NeverfadePos.Api/NeverfadePos.Api.csproj \
  --configuration Release --no-build --no-restore --output artifacts/backend-publish
test -s artifacts/backend-publish/NeverfadePos.Api.dll
echo "=== NEVERFADE POS BACKEND HOSTED CI PASSED ==="
