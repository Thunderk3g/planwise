using Planwise.Authz;
using Planwise.Config;
using Planwise.Data;

namespace Planwise.Services;

/// <summary>
/// Settings for the optional Meetings and AI feature (app/services/integrations.py).
///
/// Only the part every signed-in page needs lives here so far: <see cref="PublicStateAsync"/>,
/// which /auth/me returns as <c>ai</c>. The rest of the Python module (credentials stored
/// encrypted, limits, the usage record, the admin routes) comes with the meetings port; until
/// then no service counts as set up, so <c>ai_ready</c> and <c>meetings_ready</c> are false.
/// </summary>
public static class Integrations
{
    /// <summary>
    /// Whether the outside service for <paramref name="kind"/> ("speech" or "ai") can be used:
    /// a provider, a model and a key that can still be decrypted are saved in
    /// integration_settings. Reading the key needs the secret box of the meetings port
    /// (core/secretbox.py); until then nothing is usable.
    /// </summary>
    private static Task<bool> UsableAsync(PlanwiseDb db, Settings settings, string kind) => Task.FromResult(false);

    public static Task<bool> AiReadyAsync(PlanwiseDb db, Settings settings) => UsableAsync(db, settings, "ai");

    public static async Task<bool> MeetingsReadyAsync(PlanwiseDb db, Settings settings) =>
        await AiReadyAsync(db, settings) && await UsableAsync(db, settings, "speech");

    /// <summary>What the web app needs to know to show or hide the feature for this person.</summary>
    public static async Task<Dictionary<string, object?>> PublicStateAsync(PlanwiseDb db, Settings settings, Actor actor)
    {
        // Requester (portal-only) accounts are refused on every action of the feature.
        var access = (actor.IsAdmin || actor.AiAccess) && !actor.IsRequester;
        return new Dictionary<string, object?>
        {
            ["access"] = access,
            ["ai_ready"] = access && await AiReadyAsync(db, settings),
            ["meetings_ready"] = access && await MeetingsReadyAsync(db, settings),
        };
    }
}
