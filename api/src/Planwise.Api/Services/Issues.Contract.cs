using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;
using Planwise.Authz;
using Planwise.Data;

namespace Planwise.Services;

/// <summary>A recurrence rule for a repeating task.</summary>
public sealed class RecurrenceIn
{
    [Required, RegularExpression("^(day|week|month)$")] public string Unit { get; set; } = "";
    [Range(1, 365)] public int Interval { get; set; } = 1;
    [Range(1, 999)] public int? Remaining { get; set; }
}

/// <summary>
/// Fields for a new issue (POST /projects/{key}/issues body, and InsertIssueAsync input for
/// the demo seed, templates, automation and the ticketing portal).
/// </summary>
public sealed class IssueInput
{
    [Required(AllowEmptyStrings = true), MaxLength(1000)] public string Title { get; set; } = "";
    [MaxLength(200_000), DisallowNull] public string? DescriptionMd { get; set; } = "";
    [RegularExpression("^(task|bug|story|epic)$")] public string? Type { get; set; }
    [MaxLength(40)] public string? TemplateKey { get; set; }
    public Guid? StatusId { get; set; }
    [Range(1, 5)] public int? Priority { get; set; }
    public Guid? AssigneeId { get; set; }
    /// <summary>Not part of the HTTP body: callers such as the portal set the reporter.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public Guid? ReporterId { get; set; }
    public DateOnly? DueDate { get; set; }
    [Range(0, 999)] public int? StoryPoints { get; set; }
    public Guid? ParentId { get; set; }
    public Guid? SprintId { get; set; }
    [MaxLength(20), DisallowNull] public List<Guid>? LabelIds { get; set; }
    public Guid? TaskListId { get; set; }
    public Guid? ParentTaskId { get; set; }
    public DateOnly? StartDate { get; set; }
    [Range(0d, 9999d)] public double? EstimateHours { get; set; }
    [DisallowNull] public JsonObject? CustomFields { get; set; }
    public RecurrenceIn? Recurrence { get; set; }
}

/// <summary>Filters for issue lists (Python IssueFilters).</summary>
public sealed class IssueFilters
{
    public Guid? ProjectId { get; set; }
    public List<Guid> StatusIds { get; set; } = [];
    public List<string> Categories { get; set; } = [];
    /// <summary>"me", "none" or a user ID.</summary>
    public string? Assignee { get; set; }
    public bool ReporterMe { get; set; }
    public List<Guid> LabelIds { get; set; } = [];
    public List<string> Types { get; set; } = [];
    public List<int> Priorities { get; set; } = [];
    public DateOnly? DueFrom { get; set; }
    public DateOnly? DueTo { get; set; }
    public Guid? ParentId { get; set; }
    /// <summary>"none", "active" or a sprint ID.</summary>
    public string? Sprint { get; set; }
    public Guid? TaskListId { get; set; }
    public Guid? PhaseId { get; set; }
    public bool NotDone { get; set; }
    /// <summary>Free text: handled by Search.</summary>
    public string? Text { get; set; }
}
