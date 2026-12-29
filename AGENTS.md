# Neverfade POS Backend — agent instructions

- Use the private Buildkite hosted pipeline neverfade-pos-backend-build for .NET restore, Release build, tests and publish.
- Do not run dotnet build, dotnet test, dotnet publish or Docker builds on the VPS.
- PostgreSQL integration tests run only when the hosted agent has an available Docker daemon; never substitute the VPS.
- This pipeline is CI-only and must not deploy or restart the active Neverfade service.
- Require exact commit, passing hosted checks and verified artifact provenance before any separately authorized release.
- Do not add secrets, .env files, customer data or local build output to Git.
