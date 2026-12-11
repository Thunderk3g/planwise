using Planwise.Core;
using Planwise.Data;
using Planwise.Http;

namespace Planwise.Tests.Support;

/// <summary>
/// Signs a test client in by creating its session row directly (no /auth/login round trip),
/// for tests that are about something other than signing in.
/// </summary>
public static class DirectSignIn
{
    public static async Task<Api> SignInDirect(this TestEnv env, Api api, User user)
    {
        var token = Security.NewToken();
        var session = new UserSession
        {
            UserId = user.Id,
            TokenHash = Security.HashToken(token),
            LastActivityAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow + SessionMiddleware.AbsoluteTimeout,
        };
        await using (var db = env.Db())
        {
            db.Sessions.Add(session);
            await db.SaveChangesAsync();
        }
        api.Http.DefaultRequestHeaders.Add("Cookie", $"{SessionMiddleware.CookieName}={token}");
        api.Csrf = Security.CsrfToken(env.Settings.SecretKey, session.Id);
        return api;
    }
}
