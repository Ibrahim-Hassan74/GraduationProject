# Contributing to Wasla

First off, thank you for considering contributing to Wasla! It's people like you that make the open-source community such an amazing place to learn, inspire, and create.

## Welcome

We welcome contributions of all kinds from anyone. You don't have to be a senior developer to contribute. Whether it's reporting a bug, proposing a new feature, or improving our documentation, we appreciate your help!

## How to Fork and Clone the Repository

1. **Fork the repo** by clicking the "Fork" button in the top right corner of the GitHub page.
2. **Clone your fork** locally:
   ```bash
   git clone https://github.com/YOUR-USERNAME/GraduationProject.git
   cd GraduationProject
   ```
3. **Add the upstream remote** so you can pull the latest changes:
   ```bash
   git remote add upstream https://github.com/Ibrahim-Hassan74/GraduationProject.git
   ```

## Local Development Setup

### Required Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- [Docker & Docker Compose](https://www.docker.com/products/docker-desktop)
- [SQL Server Management Studio (SSMS)](https://learn.microsoft.com/en-us/sql/ssms/download-sql-server-management-studio-ssms) or Azure Data Studio (optional, for DB management)
- EF Core 10 CLI (`dotnet tool install --global dotnet-ef --version 10.0.16`)

### Setup Instructions

1. Copy `.env.example` to `.env` and follow the [first setup instructions](README.md#1-clone--configure-env). Reuse the original SQL passwords when reusing a volume.
2. Run `docker compose up -d --build`. Compose waits for SQL health, then completes `provision` and `migrate` before starting the API.
3. After successful setup, clear the three `WASLA_BOOTSTRAP_*` values. Keep the approved report catalog. Inspect failures with `docker compose logs migrate` and retry after correcting the cause.
4. For standalone runs, follow the [database setup and recovery instructions](README.md#3-database-setup-and-recovery).
5. Access the Swagger UI at `http://127.0.0.1:5000/swagger` (or your configured `API_PORT`).

### Station ownership on existing databases

Before rollout, back up the database and verify the station assignments for each driver and vehicle. The `StationOwnership` migration leaves existing owners unset. Managers cannot access unmapped private records. New passenger reports require an assigned driver and vehicle with the same verified owner.

Use this read-only check after migration to identify records requiring review.

```sql
SELECT 'Driver' AS RecordType, Id FROM dbo.Drivers WHERE StationId IS NULL
UNION ALL SELECT 'Microbus', Id FROM dbo.Microbuses WHERE StationId IS NULL
UNION ALL SELECT 'DriverReport', Id FROM dbo.DriverReports WHERE StationId IS NULL;
```

Use verified ownership records for drivers and vehicles. For a historical report, verify which station was responsible when the passenger submitted it. Neither route direction nor a current driver assignment establishes that history. Leave unresolved owners unset. Transfers must preserve the station recorded on existing reports and trips. Rollback stops if it would discard any assigned station. Recover from a verified backup in that case.

Before reopening gates, verify each active vehicle's assigned driver, common station ownership, confirmed driver account and current QR. Unmapped pairs cannot scan. A manager must [issue and distribute a replacement](README.md#aes-gcm-encrypted-qr-tokens) if the stored code is missing, expired or no longer matches the assignment, route or plate. Check both directions with their own fares.

### Local verification

Run these commands from the repository root with the .NET 10 SDK and PowerShell 7.3 or later. The tests use temporary files and require no SQL Server or service credentials.

```sh
dotnet build Wasla.slnx -c Release
dotnet test Wasla.slnx -c Release --no-build
pwsh -File tests/StartupConfiguration.Tests.ps1
dotnet package list --project Wasla.slnx --vulnerable --include-transitive
```

For the database suite, run `pwsh -File tests/DatabaseSetup.Tests.ps1 -EfTool dotnet-ef` after the Release build with Docker running. It starts a disposable SQL Server 2022 on a random loopback port with synthetic credentials. Omitting `-EfTool` skips the two historical database fixtures.

Run `dotnet test tests/SmartMicrobus.SqlTests -c Release` to exercise queue concurrency, trip completion races, timer replay, scheduling recovery and migration round trips. This separate project starts and removes a SQL Server 2022 container. It uses an isolated database per scenario and a separate scope per operation. A controlled clock and a recording Hangfire client simulate missed and duplicate jobs.

The authentication tests in that project start Kestrel on a random loopback port with synthetic accounts and real SignalR clients. They exercise refresh contention, revocation and passive delivery. Run them alone with `dotnet test tests/SmartMicrobus.SqlTests -c Release --filter FullyQualifiedName~AuthTests`.

## Branch Naming Convention

Please create a new branch for your work. Use the following prefixes for branch names:

- `feature/` or `feat/` for new features (e.g., `feat/add-driver-reports`)
- `bugfix/` or `fix/` for bug fixes (e.g., `fix/qr-code-validation`)
- `docs/` for documentation updates
- `chore/` for maintenance tasks

## Conventional Commits

We follow the [Conventional Commits](https://www.conventionalcommits.org/en/v1.0.0/) specification for commit messages.

- `feat: [description]` for new features
- `fix: [description]` for bug fixes
- `docs: [description]` for documentation changes
- `refactor: [description]` for code refactoring
- `test: [description]` for adding/updating tests

## Pull Request Guidelines

1. Ensure your code builds cleanly and passes all tests.
2. Ensure you have added XML comments for new API endpoints.
3. Keep PRs focused on a single issue or feature.
4. Link the PR to a specific GitHub issue (e.g., "Closes #12").
5. Request a review from the maintainers once ready.

## Coding Standards

- Follow standard C# naming conventions (PascalCase for classes/methods, camelCase for variables).
- Maintain the principles of **Clean Architecture** (do not bypass the Core layer).
- Always use `ApiResponse` or `ApiResponseWithData<T>` envelopes for controllers.
- Use asynchronous methods (`async` / `await`) for all I/O operations.

## Issue Reporting Guidelines

Before opening a new issue, please search the issue tracker to see if it has already been reported. When creating an issue, include:

- A clear, descriptive title.
- Steps to reproduce the bug.
- Expected vs actual behavior.
- Logs or error stack traces (use markdown code blocks).
