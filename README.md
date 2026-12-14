# URLBox

[فارسی](./README.fa.md)

A .NET 8 app for organizing and sharing team links. Data is stored in YAML files, so there’s no database to set up.

![URLBox dashboard with example links](./docs/dashboard-demo.png)

- Add, edit, copy, and open team links.
- Group links by environment and filter by one or more color-coded projects.
- Sign in with a shared team name and password. Admins can manage teams and their links.

## Run locally

Set the initial admin team name and password in `src/URLBox.Presentation/appsettings.json`, or use `AdminTeam__Name` and `AdminTeam__Password`.

```powershell
dotnet run --project src/URLBox.Presentation
```

Open the address printed in the terminal. URLBox creates the admin team on first startup. To change its password later, go to **Admin → Teams**.

## Data

URLBox stores team accounts and password hashes in `teams.yaml` and keeps each team's links, projects, and environments in a separate YAML file.

The default location is `src/URLBox.Presentation/App_Data/teams/`. To change it, set `Storage__Directory`. Back up the entire storage folder, including `.keys`.

Sample data is enabled by default for an empty storage folder. Set `SampleData__Enabled=false` before the first run to start without samples.

## Checks

```powershell
dotnet build URLBox.sln
dotnet run --project tests/URLBox.Checks
node tests/project-filter.checks.cjs
node tests/environment-navigation.checks.cjs
```
