using System.ComponentModel.DataAnnotations;

namespace RevolutionaryStuff.Applets.Services.Runners;

public sealed class ScheduledRunnerHostConfig
{
    public bool Enabled { get; set; } = true;

    public bool AllTenants { get; set; } = true;

    public IList<string> TenantIds { get; set; }

    [Required]
    public string Schedule { get; set; }

    public bool RunOnStartup { get; set; } = false;
}
