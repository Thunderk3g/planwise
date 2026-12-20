using System.Text.Json;

namespace Planwise.Core;

/// <summary>
/// One error catalogue and one error format for the whole API (architecture.md 8, M17).
///
/// Every error response looks like:
///   {"error": {"code": "...", "message": "...", "details": {...}, "request_id": "..."}}
/// <c>message</c> is plain English, safe to show to users, and says what to do next.
/// </summary>
public static class Errors
{
    public sealed record Spec(int Status, string Message);

    public const string NotFoundMessage =
        "We can't show this. It may not exist, or you may not be a member of this project. " +
        "Ask the person who shared the link, or a Planwise admin, to add you.";

    public static readonly IReadOnlyDictionary<string, Spec> Catalogue = new Dictionary<string, Spec>
    {
        ["bad_request"] = new(400, "Planwise couldn't understand that request."),
        ["unauthenticated"] = new(401, "Please sign in to continue."),
        ["session_expired_idle"] = new(401,
            "You were signed out after 30 minutes without activity. Sign in again; your unsaved text is kept."),
        ["session_expired_absolute"] = new(401,
            "For security, Planwise signs you out after 8 hours. Sign in again; your unsaved text is kept."),
        ["invalid_credentials"] = new(401, "That email and password don't match. Check them and try again."),
        ["forbidden"] = new(403, "You don't have permission to do that. Ask a project admin if you need access."),
        ["csrf_invalid"] = new(403, "This page is out of date. Reload the page and try again."),
        ["not_found"] = new(404, NotFoundMessage),
        ["method_not_allowed"] = new(405, "That action isn't available here."),
        ["conflict"] = new(409, "That clashes with something that already exists."),
        ["edit_conflict"] = new(409,
            "Someone else changed this while you were editing. Your text is kept; choose which version to keep."),
        ["project_archived"] = new(409,
            "This project is archived, so it can't be changed. A project admin can unarchive it."),
        ["feature_off"] = new(409,
            "Meetings and AI isn't set up on this server. A Planwise admin can add the keys in Admin, Meetings and AI."),
        ["smtp_not_configured"] = new(409,
            "Email isn't set up on this server. Ask your Planwise admin to add SMTP settings."),
        ["invite_invalid"] = new(410,
            "This invite link has expired or was already used. Ask a Planwise admin for a new one."),
        ["reset_invalid"] = new(410,
            "This password reset link has expired or was already used. Request a new one."),
        ["file_missing"] = new(410, "This file isn't on the server any more (it was not in the last backup)."),
        ["payload_too_large"] = new(413, "That is too large. Files can be up to 25 MB; other requests up to 1 MB."),
        ["unsupported_file_type"] = new(415,
            "Planwise can't accept this kind of file. Allowed: images (PNG, JPEG, GIF, WebP), PDF, " +
            "text, CSV, Word, Excel, PowerPoint, and OpenDocument text or spreadsheets."),
        ["validation_failed"] = new(422,
            "Some of the information isn't valid. Check the highlighted fields and try again."),
        ["account_locked"] = new(429,
            "Too many failed sign-ins for this account. Try again later, or ask a Planwise admin to clear the lock."),
        ["licence_ended"] = new(403,
            "The Planwise licence ended, so Planwise is read-only: you can view and export, but not change anything. Ask Wisp-tech to renew it."),
        ["user_limit"] = new(409,
            $"Planwise is licensed for at most {Services.Licence.MaxUsers} people, and every place is taken. Deactivate someone who no longer needs Planwise, or cancel an open invite, to free a place."),
        ["rate_limited"] = new(429, "You're doing that too often. Wait a moment and try again."),
        ["upload_cap"] = new(429, "You've reached today's upload limit. Try again tomorrow, or ask a Planwise admin."),
        ["ai_limit"] = new(429, "The limit for Meetings and AI is used up. Ask a Planwise admin to raise it."),
        ["internal_error"] = new(500,
            "Something went wrong on our side. Try again; if it keeps happening, tell your Planwise admin and quote the reference."),
        ["provider_error"] = new(502, "The outside service Planwise uses for this returned an error. Try again."),
        ["service_unavailable"] = new(503, "Planwise is having trouble right now. Try again in a minute."),
        ["disk_full"] = new(507, "The server is running out of space, so uploads are paused. Tell your Planwise admin."),
    };

    public static Dictionary<string, object?> Body(string code, string message, object? details = null) => new()
    {
        ["error"] = new Dictionary<string, object?>
        {
            ["code"] = code,
            ["message"] = message,
            ["details"] = details ?? new Dictionary<string, object?>(),
            ["request_id"] = RequestContext.RequestId,
        },
    };

    /// <summary>Write an error response directly (middleware that runs before routing).</summary>
    public static async Task WriteAsync(HttpContext http, string code, int? status = null, string? message = null,
        object? details = null, IDictionary<string, string>? headers = null)
    {
        var spec = Catalogue[code];
        http.Response.StatusCode = status ?? spec.Status;
        http.Response.ContentType = "application/json";
        if (headers is not null)
            foreach (var (k, v) in headers) http.Response.Headers[k] = v;
        await JsonSerializer.SerializeAsync(http.Response.Body, Body(code, message ?? spec.Message, details), Json.Options);
    }
}

/// <summary>An error with a catalogue code. Thrown anywhere; the error middleware answers it.</summary>
public class AppError : Exception
{
    public string Code { get; }
    public int Status { get; }
    public object Details { get; }
    public IDictionary<string, string>? Headers { get; }

    public AppError(string code, string? message = null, object? details = null, IDictionary<string, string>? headers = null)
        : base(message ?? Errors.Catalogue[code].Message)
    {
        Code = code;
        Status = Errors.Catalogue[code].Status;
        Details = details ?? new Dictionary<string, object?>();
        Headers = headers;
    }

    /// <summary>422 for one field, in the same shape as request validation errors.</summary>
    public static AppError Field(string field, string problem) => new(
        "validation_failed", problem,
        new Dictionary<string, object?> { ["fields"] = new[] { new Dictionary<string, object?> { ["field"] = field, ["problem"] = problem } } });
}

/// <summary>The request ID of the current request, for error bodies and logs.</summary>
public static class RequestContext
{
    private static readonly AsyncLocal<string?> Current = new();

    public static string? RequestId
    {
        get => Current.Value;
        set => Current.Value = value;
    }
}
