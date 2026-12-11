using Planwise.Data;

namespace Planwise.Services;

public static partial class Planning
{
    /// <summary>Everything the Tasks tree and the Gantt need, in one response (planning.outline). Reports use it too.</summary>
    public static partial Task<Dictionary<string, object?>> OutlineAsync(PlanwiseDb db, Project project);
}
