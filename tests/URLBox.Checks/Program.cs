using System.IO.Compression;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using URLBox.Domain.Entities;

using URLBox.Infrastructure.Storage;
using URLBox.Presentation.Authentication;
using URLBox.Presentation.Controllers;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

var directory = Path.Combine(Path.GetTempPath(), "urlbox-checks-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(directory);
var checks = 0;
try
{
    var store = new YamlTeamStore(directory);
    await store.EnsureAdminAsync("admin", "admin1234", true);
    var teams = await store.GetTeamsAsync();
    Check(teams.Count == 2 && Directory.GetFiles(directory, "*.yaml").Length == 3, "teams.yaml plus a named URL file for each team");
    var admin = teams.Single(t => t.IsAdmin);
    var demo = teams.Single(t => !t.IsAdmin);
    Check(demo.Urls.Count == 3 && demo.Projects.Count == 2, "Sample URLs and projects");
    Check(demo.Projects.Select(p => p.Color).Distinct().Count() == 2
        && demo.Projects.All(p => ProjectColor.IsValid(p.Color)), "Existing projects receive distinct default colors");
    var yaml = await File.ReadAllTextAsync(Path.Combine(directory, demo.Name + ".yaml"));
    var legacyYaml = System.Text.RegularExpressions.Regex.Replace(yaml, @"(?m)^environments:\r?\n(?:- [^\r\n]*\r?\n)*", "");
    legacyYaml = System.Text.RegularExpressions.Regex.Replace(legacyYaml, @"(?m)^\s+isHidden: false\r?\n", "");
    await File.WriteAllTextAsync(Path.Combine(directory, demo.Name + ".yaml"), legacyYaml);
    var legacyRead = await new YamlTeamStore(directory).GetAsync(demo.Id);
    Check(legacyRead!.Urls.All(u => !u.IsHidden), "Existing URLs are visible by default");
    Check(legacyRead!.Environments!.SequenceEqual(new[] { "Dev", "Stage", "Prod" }) && legacyRead.Urls.Count == 3,
        "Existing YAML without environments retains its URL environment names");
    await File.WriteAllTextAsync(Path.Combine(directory, demo.Name + ".yaml"), yaml);
    if (args.Length == 2 && args[0] == "--write-sample")
    {
        var sampleStore = new YamlTeamStore(args[1]);
        await sampleStore.EnsureAdminAsync("admin", "Admin#123", true);
        Check(await sampleStore.AuthenticateAsync("Profit", "profit1234") is not null
            && await sampleStore.AuthenticateAsync("admin", "Admin#123") is not null, "Repository sample logins work");
    }
    Check(yaml.Contains("urls:") && yaml.Contains("projects:") && !yaml.Contains("passwordHash") && !(await File.ReadAllTextAsync(Path.Combine(directory, "teams.yaml"))).Contains("profit1234"), "URL YAML excludes credentials; teams.yaml stores hashes");
    Check(await store.AuthenticateAsync(" PROFIT ", "profit1234") is not null && await store.AuthenticateAsync("Profit", "wrong") is null, "Shared team login and wrong-password rejection");
    await store.EnsureAdminAsync("admin", "changed-password", true);
    Check((await store.GetTeamsAsync()).Count == 2 && await store.AuthenticateAsync("admin", "admin1234") is not null, "Repeated startup does not overwrite existing data or credentials");
    var fresh = new YamlTeamStore(directory);
    Check((await fresh.GetAsync(demo.Id))!.Urls.Count == 3, "Team data survives store restart");
    var custom = await store.CreateAsync("تیم تست نمونه", "test1234");
    Check((await fresh.GetAsync(custom.Id))!.Environments!.Count == 0, "New teams start without predefined environments");
    await store.SaveEnvironmentAsync(custom.Id, "Stage");
    await store.SaveEnvironmentAsync(custom.Id, "Dev");
    await store.SaveEnvironmentAsync(custom.Id, "Beta custom");
    await Reject<InvalidOperationException>(() => store.SaveEnvironmentAsync(custom.Id, "stage"));
    await Reject<InvalidOperationException>(() => store.SaveEnvironmentAsync(custom.Id, " "));
    Check((await fresh.GetAsync(custom.Id))!.Environments!.SequenceEqual(new[] { "Stage", "Dev", "Beta custom" }),
        "Custom environments persist in creation order and reject duplicate or empty names");
    Check((await fresh.GetAsync(custom.Id))!.Name == custom.Name, "Persian and special characters round trip through YAML");
    await Reject<InvalidOperationException>(() => store.CreateAsync("Profit", "abcd"));
    Check(Directory.GetFiles(directory,"*.yaml").Length == 4, "Duplicate names do not create files");
    await Reject<InvalidOperationException>(() => store.GetAsync("../../outside"));
    await Reject<InvalidOperationException>(() => store.CreateAsync("../outside", "abcd"));
    await Reject<InvalidOperationException>(() => store.CreateAsync("teams", "abcd"));
    await Reject<InvalidOperationException>(() => store.CreateAsync("CON", "abcd"));
    checks++;
    var orphan = Path.Combine(directory, "Unregistered.yaml");
    await File.WriteAllTextAsync(orphan, "user-owned contents");
    await Reject<InvalidOperationException>(() => store.CreateAsync("Unregistered", "abcd"));
    Check(await File.ReadAllTextAsync(orphan) == "user-owned contents", "Creating a team cannot overwrite an unregistered file");
    await store.SaveProjectAsync(custom.Id, null, "Project: #1");
    await store.SaveUrlAsync(custom.Id, null, " https://example.com/?q=a&b=c ", " Unicode توضیح: #yes ", "Stage", new[] { "Project: #1", "project: #1" });
    var saved = (await fresh.GetAsync(custom.Id))!;
    Check(saved.Urls.Single().UrlValue == "https://example.com/?q=a&b=c" && saved.Urls.Single().ProjectIds.Count == 1, "URL details trim and project selection deduplicates");
    await store.ReorderEnvironmentsAsync(custom.Id, new[] { "Beta custom", "stage", "Dev" });
    var reordered = (await new YamlTeamStore(directory).GetAsync(custom.Id))!;
    Check(reordered.Environments!.SequenceEqual(new[] { "Beta custom", "Stage", "Dev" })
        && reordered.Urls.Single().Environment == "Stage" && reordered.Urls.Single().UrlValue == saved.Urls.Single().UrlValue,
        "Environment order persists across store instances without changing URLs or canonical names");
    var beforeInvalidOrder = await File.ReadAllTextAsync(Path.Combine(directory, custom.Name + ".yaml"));
    await Reject<InvalidOperationException>(() => store.ReorderEnvironmentsAsync(custom.Id, new[] { "Stage", "stage", "Dev" }));
    await Reject<InvalidOperationException>(() => store.ReorderEnvironmentsAsync(custom.Id, new[] { "Stage", "Dev" }));
    await Reject<InvalidOperationException>(() => store.ReorderEnvironmentsAsync(custom.Id, new[] { "Stage", "Dev", "Missing" }));
    await Reject<InvalidOperationException>(() => store.ReorderEnvironmentsAsync(custom.Id, Array.Empty<string>()));
    Check(beforeInvalidOrder == await File.ReadAllTextAsync(Path.Combine(directory, custom.Name + ".yaml")),
        "Duplicate, stale, unknown and empty environment orders leave the team file unchanged");
    await store.SaveEnvironmentAsync(custom.Id, "QA تست", "Stage");
    Check((await fresh.GetAsync(custom.Id))!.Urls.Single().Environment == "QA تست", "Renaming an environment preserves its URLs and supports Unicode");
    await Reject<InvalidOperationException>(() => store.DeleteEnvironmentAsync(custom.Id, "QA تست"));
    await store.DeleteEnvironmentAsync(custom.Id, "Beta custom");
    Check(!(await fresh.GetAsync(custom.Id))!.Environments!.Contains("Beta custom"), "Unused environments can be deleted");
    await store.SaveProjectAsync(custom.Id, 1, "Renamed");
    await store.SaveProjectAsync(custom.Id, 1, "Renamed", "#abcdef");
    Check((await fresh.GetAsync(custom.Id))!.Projects.Single().Color == "#ABCDEF", "Project color persists across store instances");
    await store.SaveProjectAsync(custom.Id, 1, "Renamed");
    Check((await fresh.GetAsync(custom.Id))!.Projects.Single().Color == "#ABCDEF", "Renaming without a color preserves the saved color");
    await Reject<InvalidOperationException>(() => store.SaveProjectAsync(custom.Id, 1, "Renamed", "red;display:none"));
    Check((await fresh.GetAsync(custom.Id))!.Projects.Single().Color == "#ABCDEF", "Invalid project colors cannot change stored data");
    Check(ProjectColor.Foreground("#FFFFFF") == "#000000" && ProjectColor.Foreground("#000000") == "#FFFFFF", "Tag text contrasts with light and dark colors");
    Check((await fresh.GetAsync(custom.Id))!.Urls.Single().ProjectIds.Single() == 1, "Project rename preserves URL assignment");
    var original = await File.ReadAllTextAsync(Path.Combine(directory, custom.Name + ".yaml"));
    await Reject<InvalidOperationException>(() => store.SaveUrlAsync(custom.Id, 1, "javascript:alert(1)", "Unsafe", "Dev", new[] { "Renamed" }));
    await Reject<InvalidOperationException>(() => store.SaveUrlAsync(custom.Id, 1, "https://example.com", "Bad", "Missing", new[] { "Renamed" }));
    await Reject<InvalidOperationException>(() => store.SaveUrlAsync(custom.Id, 1, "https://example.com", "Bad", "Dev", new[] { "Other team's project" }));
    await Reject<InvalidOperationException>(() => store.DeleteProjectAsync(custom.Id, 1));
    Check(original == await File.ReadAllTextAsync(Path.Combine(directory, custom.Name + ".yaml")), "Invalid edits and project deletion do not change the file");
    var controller = ControllerFor(custom);
    Check(await controller.SaveEnvironment("Forbidden", teamId: demo.Id) is ForbidResult
        && await controller.DeleteEnvironment("Dev", demo.Id) is ForbidResult
        && await controller.ReorderEnvironments(new() { "Prod", "Dev", "Stage" }, demo.Id) is ForbidResult, "Environment changes cannot cross team boundaries");
    Check(await controller.ReorderEnvironments(new() { "Dev", "QA تست" }) is RedirectToActionResult
        && (await fresh.GetAsync(custom.Id))!.Environments!.SequenceEqual(new[] { "Dev", "QA تست" }),
        "Teams can save their own environment order");
    Check(await ControllerFor(admin).ReorderEnvironments(new() { "Prod", "Dev", "Stage" }, demo.Id) is RedirectToActionResult
        && (await fresh.GetAsync(demo.Id))!.Environments!.SequenceEqual(new[] { "Prod", "Dev", "Stage" }),
        "Admins can reorder the selected team's environments");
    Check(await controller.SaveEnvironment("Preview") is RedirectToActionResult
        && (await fresh.GetAsync(custom.Id))!.Environments!.Contains("Preview"), "Teams can create their own environments");
    Check(await ControllerFor(admin).SaveEnvironment("Admin Preview", teamId: demo.Id) is RedirectToActionResult
        && (await fresh.GetAsync(demo.Id))!.Environments!.Contains("Admin Preview"), "Admins can manage selected team environments");
    Check(await controller.SaveProject("Renamed", 1, projectColor: "#000000") is RedirectToActionResult
        && (await fresh.GetAsync(custom.Id))!.Projects.Single().Color == "#000000", "Teams can configure their own project colors");
    var previousColor = (await fresh.GetAsync(demo.Id))!.Projects.Single(p => p.Id == 1).Color;
    Check(await controller.SaveProject("Documentation", 1, demo.Id, projectColor: "#000000") is ForbidResult
        && (await fresh.GetAsync(demo.Id))!.Projects.Single(p => p.Id == 1).Color == previousColor,
        "Teams cannot change another team's project colors");
    Check(await ControllerFor(admin).SaveProject("Documentation", 1, demo.Id, projectColor: "#C2410C") is RedirectToActionResult
        && (await fresh.GetAsync(demo.Id))!.Projects.Single(p => p.Id == 1).Color == "#C2410C", "Admin can set a selected team's project color");
    Check(await controller.EditUrl(1, "https://forbidden.example.com", "Forbidden", "Dev", new() { "Documentation" }, demo.Id) is ForbidResult, "Teams cannot edit another team's URLs");
    Check(await controller.DeleteUrl(1, demo.Id) is ForbidResult, "Teams cannot delete another team's URLs");
    Check(await controller.AddUrl("https://forbidden.example.com", "Forbidden", "Dev", new() { "Documentation" }, demo.Id) is ForbidResult, "Teams cannot add URLs to another team");
    Check(await controller.SaveProject("Forbidden", teamId: demo.Id) is ForbidResult && await controller.DeleteProject(1, demo.Id) is ForbidResult, "Project changes cannot cross team boundaries");
    Check((await store.GetAsync(demo.Id))!.Urls[0].Description == demo.Urls[0].Description, "Cross-team requests preserve target data");
    var visibilityAdmin = AdminControllerFor(admin);
    var otherTeamBeforeVisibility = await File.ReadAllTextAsync(Path.Combine(directory, custom.Name + ".yaml"));
    Check(await AdminControllerFor(custom).SetUrlVisibility(demo.Id, 1, true) is ForbidResult,
        "Regular teams cannot change URL visibility through the admin endpoint");
    Check(await visibilityAdmin.SetUrlVisibility(demo.Id, 1, true) is RedirectToActionResult
        && (await new YamlTeamStore(directory).GetAsync(demo.Id))!.Urls.Single(u => u.Id == 1).IsHidden,
        "Admins can hide a URL and its visibility persists across store instances");
    var teamPage = (ViewResult)await ControllerFor(demo).Index();
    Check(((List<URLBox.Application.ViewModel.UrlViewModel>)teamPage.Model!).All(u => u.Id != 1),
        "Hidden URLs are excluded from the team page model");
    var adminPage = (ViewResult)await visibilityAdmin.Dashboard(demo.Id);
    Check(((URLBox.Presentation.Models.AdminDashboardViewModel)adminPage.Model!).Urls.Single(u => u.Id == 1).IsHidden,
        "Admin dashboard retains hidden URLs with their visibility state");
    var homeAdmin = ControllerFor(admin);
    var allTeamPage = (ViewResult)await homeAdmin.Index();
    var allTeamUrls = (List<URLBox.Application.ViewModel.UrlViewModel>)allTeamPage.Model!;
    var currentTeams = await store.GetTeamsAsync();
    Check(allTeamUrls.Count == currentTeams.Sum(t => t.Urls.Count)
        && allTeamUrls.Any(u => u.TeamId == demo.Id && u.Id == 1 && u.IsHidden)
        && allTeamUrls.Select(u => (u.TeamId, u.Id)).Distinct().Count() == allTeamUrls.Count,
        "Admin home includes every team's URLs, including hidden URLs and repeated IDs across teams");
    Check((bool)homeAdmin.ViewData["AllTeams"]!
        && ((List<URLBox.Application.ViewModel.TeamOptionViewModel>)homeAdmin.ViewData["Teams"]!).Count == currentTeams.Count
        && homeAdmin.User.FindFirstValue(ClaimTypes.NameIdentifier) == admin.Id,
        "Admin team selector lists all teams without changing the signed-in identity");
    var selectedTeamPage = (ViewResult)await homeAdmin.Index(demo.Id);
    Check(((List<URLBox.Application.ViewModel.UrlViewModel>)selectedTeamPage.Model!).All(u => u.TeamId == demo.Id)
        && (string)homeAdmin.ViewData["TeamId"]! == demo.Id
        && ((List<string>)homeAdmin.ViewData["Environments"]!).SequenceEqual((await fresh.GetAsync(demo.Id))!.Environments!)
        && ((List<URLBox.Application.ViewModel.ProjectViewModel>)homeAdmin.ViewData["Projects"]!).Count == demo.Projects.Count,
        "Selecting a team on admin home scopes URLs, projects, environments and management forms to that team");
    Check(await homeAdmin.Index(Guid.NewGuid().ToString("N")) is NotFoundResult,
        "Admin team selection rejects missing teams");
    Check(await ControllerFor(custom).Index(demo.Id) is ForbidResult
        && await ControllerFor(custom).Index("all") is ForbidResult,
        "Regular teams cannot browse another team or the all-teams view through the home query");
    var ownTeamHome = ControllerFor(custom);
    var ownTeamPage = (ViewResult)await ownTeamHome.Index(custom.Id);
    Check(((List<URLBox.Application.ViewModel.UrlViewModel>)ownTeamPage.Model!).All(u => u.TeamId == custom.Id && !u.IsHidden)
        && ((List<URLBox.Application.ViewModel.TeamOptionViewModel>)ownTeamHome.ViewData["Teams"]!).Count == 0,
        "Regular team home remains scoped to its own visible URLs without a team selector");
    var emptyTeam = await store.CreateAsync("Empty Home Team", "empty1234");
    var emptyHome = (ViewResult)await homeAdmin.Index(emptyTeam.Id);
    Check(((List<URLBox.Application.ViewModel.UrlViewModel>)emptyHome.Model!).Count == 0
        && (string)homeAdmin.ViewData["TeamId"]! == emptyTeam.Id,
        "Admin can select an empty team and manage its first environments and projects");
    await store.DeleteAsync(emptyTeam.Id);
    var hiddenBackup = System.Text.Encoding.UTF8.GetString(await store.CreateTeamBackupAsync(demo.Id));
    await visibilityAdmin.SetUrlVisibility(demo.Id, 1, false);
    Check(((List<URLBox.Application.ViewModel.UrlViewModel>)((ViewResult)await ControllerFor(demo).Index()).Model!).Any(u => u.Id == 1),
        "Showing a URL restores it to the team page");
    await store.RestoreTeamBackupAsync(demo.Id, hiddenBackup);
    Check((await fresh.GetAsync(demo.Id))!.Urls.Single(u => u.Id == 1).IsHidden,
        "Team backup and restore preserve URL visibility");
    var hiddenUrl = (await fresh.GetAsync(demo.Id))!.Urls.Single(u => u.Id == 1);
    await store.SaveUrlAsync(demo.Id, hiddenUrl.Id, hiddenUrl.UrlValue, hiddenUrl.Description, hiddenUrl.Environment, new[] { "Documentation" });
    Check((await fresh.GetAsync(demo.Id))!.Urls.Single(u => u.Id == 1).IsHidden,
        "Editing URL details preserves its hidden state");
    var beforeMissingUrl = await File.ReadAllTextAsync(Path.Combine(directory, demo.Name + ".yaml"));
    await Reject<InvalidOperationException>(() => store.SetUrlVisibilityAsync(demo.Id, int.MaxValue, true));
    Check(beforeMissingUrl == await File.ReadAllTextAsync(Path.Combine(directory, demo.Name + ".yaml"))
        && otherTeamBeforeVisibility == await File.ReadAllTextAsync(Path.Combine(directory, custom.Name + ".yaml")),
        "Visibility changes target only the selected URL and reject missing URL IDs");
    await visibilityAdmin.SetUrlVisibility(demo.Id, 1, false);
    var result = await ControllerFor(admin).EditUrl(1, "https://updated.example.com", "Admin edit", "Prod", new() { "Documentation" }, demo.Id);
    Check(result is RedirectToActionResult && (await fresh.GetAsync(demo.Id))!.Urls[0].Description == "Admin edit", "Admin can edit a selected team's URLs");
    result = await ControllerFor(custom).EditUrl(1, "https://own.example.com", "Own edit", "Dev", new() { "Renamed" });
    Check(result is RedirectToActionResult && (await fresh.GetAsync(custom.Id))!.Urls[0].Description == "Own edit", "Teams can edit their own URLs");
    await Task.WhenAll(Enumerable.Range(0, 12).Select(i => (i % 2 == 0 ? store : fresh).SaveUrlAsync(custom.Id, null,
        "https://example.com/" + i, "Concurrent " + i, "Dev", new[] { "Renamed" })));
    saved = (await store.GetAsync(custom.Id))!;
    Check(saved.Urls.Count == 13 && saved.Urls.Select(u => u.Id).Distinct().Count() == 13, "Concurrent store instances retain every write with unique IDs");
    var oldName = custom.Name;
    await store.UpdateAsync(custom.Id, "Profit Local", null, false);
    custom.Name = "Profit Local";
    Check(File.Exists(Path.Combine(directory, custom.Name + ".yaml")) && !File.Exists(Path.Combine(directory, oldName + ".yaml"))
        && (await fresh.GetAsync(custom.Id))!.Urls.Count == 13, "Team rename moves its named URL file and preserves data");
    var session = saved.SessionVersion;
    await store.UpdateAsync(custom.Id, custom.Name, "new1234", false);
    Check(await store.AuthenticateAsync(custom.Name, "test1234") is null && await store.AuthenticateAsync(custom.Name, "new1234") is not null
        && (await store.GetAsync(custom.Id))!.SessionVersion != session, "Password changes invalidate old sessions and old password");
    await Reject<InvalidOperationException>(() => store.DeleteAsync(admin.Id));
    await Reject<InvalidOperationException>(() => store.UpdateAsync(admin.Id, admin.Name, null, false));
    checks++;
    await store.DeleteUrlAsync(custom.Id, 1);
    await store.SaveUrlAsync(custom.Id, null, "https://example.com/new", "New", "Dev", new[] { "Renamed" });
    Check((await store.GetAsync(custom.Id))!.Urls.Max(u => u.Id) == 14, "Deleted URL IDs are never reused");
    await store.DeleteAsync(custom.Id);
    Check(await store.GetAsync(custom.Id) is null && !File.Exists(Path.Combine(directory, custom.Name + ".yaml")), "Deleting a team removes only its own file");
    var legacyDirectory = Path.Combine(directory, "legacy");
    Directory.CreateDirectory(legacyDirectory);
    var legacyPath = Path.Combine(legacyDirectory, demo.Id + ".yaml");
    await File.WriteAllTextAsync(legacyPath, new SerializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).Build().Serialize(demo));
    var legacyStore = new YamlTeamStore(legacyDirectory);
    Check((await legacyStore.GetTeamsAsync()).Single().Urls.Count == 3
        && File.Exists(Path.Combine(legacyDirectory, "teams.yaml")) && File.Exists(Path.Combine(legacyDirectory, "Profit.yaml"))
        && !File.Exists(legacyPath), "Previous YAML layout converts without losing URLs");
    Check(await legacyStore.AuthenticateAsync("Profit", "profit1234") is not null, "YAML conversion retains team credentials");
    var backupTeam = await store.CreateAsync("Backup Test", "backup1234");
    await store.SaveEnvironmentAsync(backupTeam.Id, "Prod");
    await store.SaveEnvironmentAsync(backupTeam.Id, "Dev");
    await store.SaveProjectAsync(backupTeam.Id, null, "Backup project", "#123456");
    await store.SaveUrlAsync(backupTeam.Id, null, "https://backup.example.com", "Backup URL", "Prod", new[] { "Backup project" });
    var teamBackupController = BackupControllerFor(backupTeam);
    var teamDownload = (FileContentResult)await teamBackupController.Download();
    var teamBackupYaml = System.Text.Encoding.UTF8.GetString(teamDownload.FileContents);
    Check(teamDownload.ContentType == "application/yaml" && teamDownload.FileDownloadName.EndsWith(".yaml")
        && teamBackupYaml.Contains(backupTeam.Id) && !teamBackupYaml.Contains(demo.Id)
        && !teamBackupYaml.Contains("passwordHash") && !teamBackupYaml.Contains("sessionVersion"),
        "Team download includes only its own YAML data without account credentials");
    await store.UpdateAsync(backupTeam.Id, "Backup Renamed", null, false);
    await store.SaveEnvironmentAsync(backupTeam.Id, "Preview");
    await store.SaveProjectAsync(backupTeam.Id, 1, "Changed", "#ABCDEF");
    var registryBeforeRestore = await File.ReadAllTextAsync(Path.Combine(directory, "teams.yaml"));
    var otherTeamBeforeRestore = await File.ReadAllTextAsync(Path.Combine(directory, demo.Name + ".yaml"));
    Check(await teamBackupController.Restore(Upload(teamBackupYaml), true) is RedirectToActionResult,
        "Signed-in teams can upload and restore their own backup");
    var restoredTeam = (await fresh.GetAsync(backupTeam.Id))!;
    Check(restoredTeam.Name == "Backup Renamed" && restoredTeam.Environments!.SequenceEqual(new[] { "Prod", "Dev" })
        && restoredTeam.Projects.Single().Name == "Backup project" && restoredTeam.Projects.Single().Color == "#123456"
        && restoredTeam.Urls.Single().UrlValue == "https://backup.example.com"
        && await store.AuthenticateAsync("Backup Renamed", "backup1234") is not null,
        "Team restore recovers data and order while preserving the current team name and password");
    Check(registryBeforeRestore == await File.ReadAllTextAsync(Path.Combine(directory, "teams.yaml"))
        && otherTeamBeforeRestore == await File.ReadAllTextAsync(Path.Combine(directory, demo.Name + ".yaml")),
        "Team restore does not change the registry or other teams");
    var beforeRejectedRestores = await File.ReadAllTextAsync(Path.Combine(directory, "Backup Renamed.yaml"));
    foreach (var invalidBackup in new[] {
        System.Text.Encoding.UTF8.GetString(await store.CreateTeamBackupAsync(demo.Id)),
        "teamId: [invalid YAML",
        teamBackupYaml + "\npasswordHash: injected\n",
        teamBackupYaml.Replace("https://backup.example.com", "javascript:alert(1)"),
        teamBackupYaml.Replace("environment: Prod", "environment: Missing"),
        "" })
        await Reject<InvalidOperationException>(() => store.RestoreTeamBackupAsync(backupTeam.Id, invalidBackup));
    Check(beforeRejectedRestores == await File.ReadAllTextAsync(Path.Combine(directory, "Backup Renamed.yaml")),
        "Foreign, malformed, unsafe and empty backups are rejected without changing stored data");
    var rejectedController = BackupControllerFor(backupTeam);
    await rejectedController.Restore(Upload(teamBackupYaml), false);
    Check(rejectedController.TempData.ContainsKey("RestoreError"), "Restore requires confirmation before replacing team data");
    await rejectedController.Restore(Upload(teamBackupYaml, "backup.zip"), true);
    Check(rejectedController.TempData.ContainsKey("RestoreError")
        && beforeRejectedRestores == await File.ReadAllTextAsync(Path.Combine(directory, "Backup Renamed.yaml")),
        "Unsupported uploads leave the team's data intact");
    var anonymousBackup = new TeamBackupController(store) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
    Check(await anonymousBackup.Download() is ForbidResult && await anonymousBackup.Restore(null, true) is ForbidResult,
        "Backup and restore require a signed-in team");
    await store.DeleteAsync(backupTeam.Id);
    var backupResult = (FileContentResult)await new AdminController(store).Backup();
    Check(backupResult.ContentType == "application/zip" && backupResult.FileDownloadName.StartsWith("URLBox-backup-")
        && backupResult.FileDownloadName.EndsWith(".zip"), "Backup downloads as a dated ZIP attachment");
    using (var backup = new ZipArchive(new MemoryStream(backupResult.FileContents), ZipArchiveMode.Read))
    {
        var expectedFiles = Directory.GetFiles(directory, "*.yaml").Select(Path.GetFileName).OrderBy(n => n).ToList();
        Check(backup.Entries.Select(e => e.FullName).OrderBy(n => n).SequenceEqual(expectedFiles),
            "Backup contains all root YAML files, excluding locks and subdirectories");
        foreach (var entry in backup.Entries)
        {
            using var contents = new MemoryStream();
            await using var source = entry.Open();
            await source.CopyToAsync(contents);
            Check(contents.ToArray().SequenceEqual(await File.ReadAllBytesAsync(Path.Combine(directory, entry.FullName))),
                "Backup preserves the exact bytes of " + entry.FullName);
        }
        var restoreDirectory = Path.Combine(directory, "restored");
        backup.ExtractToDirectory(restoreDirectory);
        var restoredStore = new YamlTeamStore(restoreDirectory);
        var restoredDemo = await restoredStore.AuthenticateAsync("Profit", "profit1234");
        var currentDemo = (await store.GetAsync(demo.Id))!;
        Check(restoredDemo is not null && restoredDemo.Environments!.SequenceEqual(currentDemo.Environments!)
            && restoredDemo.Urls.Count == currentDemo.Urls.Count && restoredDemo.Projects.Count == currentDemo.Projects.Count,
            "Extracted backup restores team login, environments, URLs and projects");
    }
    Check(typeof(AdminController).GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), true)
        .Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>().Any(a => a.Roles == "Administrator"),
        "Backup controller requires the administrator role");
    var badPath = Path.Combine(directory, demo.Name + ".yaml");
    await File.WriteAllTextAsync(badPath, "name: [invalid YAML");
    await Reject<InvalidDataException>(() => store.SaveProjectAsync(demo.Id, null, "Cannot overwrite"));
    Check(await File.ReadAllTextAsync(badPath) == "name: [invalid YAML", "Malformed YAML is reported and never overwritten");
    Check(Directory.GetFiles(directory, "*.tmp").Length == 0, "Atomic writes leave no temporary files");
    var registryPath = Path.Combine(directory, "teams.yaml");
    await File.WriteAllTextAsync(registryPath, "teams: [invalid YAML");
    await Reject<InvalidDataException>(() => store.CreateAsync("No overwrite", "abcd"));
    Check(await File.ReadAllTextAsync(registryPath) == "teams: [invalid YAML", "Malformed registry is never overwritten");
    Console.WriteLine($"Passed {checks} YAML persistence, team access, CRUD, sample data, password and concurrency checks.");

    HomeController ControllerFor(Team team)
    {
        var context = new DefaultHttpContext { User = TeamCookieEvents.PrincipalFor(team) };
        return new HomeController(store)
        {
            ControllerContext = new ControllerContext { HttpContext = context },
            TempData = new TempDataDictionary(context, new MemoryTempDataProvider())
        };
    }
    AdminController AdminControllerFor(Team team)
    {
        var context = new DefaultHttpContext { User = TeamCookieEvents.PrincipalFor(team) };
        return new AdminController(store)
        {
            ControllerContext = new ControllerContext { HttpContext = context },
            TempData = new TempDataDictionary(context, new MemoryTempDataProvider())
        };
    }
    TeamBackupController BackupControllerFor(Team team)
    {
        var context = new DefaultHttpContext { User = TeamCookieEvents.PrincipalFor(team) };
        return new TeamBackupController(store)
        {
            ControllerContext = new ControllerContext { HttpContext = context },
            TempData = new TempDataDictionary(context, new MemoryTempDataProvider())
        };
    }
    IFormFile Upload(string content, string name = "backup.yaml")
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(content);
        return new FormFile(new MemoryStream(bytes), 0, bytes.Length, "backupFile", name);
    }
    void Check(bool value, string message)
    {
        if (!value) throw new Exception(message);
        checks++;
    }
}
finally
{
    var expected = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
    if (Path.GetFullPath(directory).StartsWith(expected, StringComparison.OrdinalIgnoreCase)) Directory.Delete(directory, true);
}

static async Task Reject<T>(Func<Task> action) where T : Exception
{
    try { await action(); }
    catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}.");
}

sealed class MemoryTempDataProvider : ITempDataProvider
{
    public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
    public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
}
