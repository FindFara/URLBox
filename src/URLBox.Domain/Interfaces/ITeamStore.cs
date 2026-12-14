using URLBox.Domain.Entities;

namespace URLBox.Domain.Interfaces;

public interface ITeamStore
{
    Task<List<Team>> GetTeamsAsync();
    Task<byte[]> CreateBackupAsync();
    Task<byte[]> CreateTeamBackupAsync(string teamId);
    Task RestoreTeamBackupAsync(string teamId, string yaml);
    Task<Team?> GetAsync(string id);
    Task<Team?> AuthenticateAsync(string name, string password);
    Task EnsureAdminAsync(string name, string password, bool seedSampleData = false);
    Task<Team> CreateAsync(string name, string password, bool isAdmin = false);
    Task UpdateAsync(string id, string name, string? password, bool isAdmin);
    Task DeleteAsync(string id);
    Task SaveUrlAsync(string teamId, int? id, string url, string description, string environment, IEnumerable<string> projects);
    Task SaveEnvironmentAsync(string teamId, string name, string? originalName = null);
    Task DeleteEnvironmentAsync(string teamId, string name);
    Task ReorderEnvironmentsAsync(string teamId, IEnumerable<string> environmentNames);
    Task DeleteUrlAsync(string teamId, int id);
    Task SetUrlVisibilityAsync(string teamId, int id, bool isHidden);
    Task SaveProjectAsync(string teamId, int? id, string name, string? color = null);
    Task DeleteProjectAsync(string teamId, int id);
}
