using MUD.Contracts;
using MUD.Web.Services;

namespace MUD.Web.Tests;

// A fake of core's sign-in, session and own-player calls as the web sees them. Tests drive the outcome; nothing here touches a database or a socket.
public class FakeSessionClient : ISessionClient
{
    public AuthResult AuthenticateResult { get; set; } = AuthResult.AuthOk;
    public string IssuedToken { get; set; } = "token-1";
    public bool Unavailable { get; set; }
    public List<(string Name, string Password, string RemoteKey)> Authentications { get; } = new();
    public List<string> LoggedOut { get; } = new();
    public Dictionary<string, SessionInfoReply> Sessions { get; } = new();
    public PasswordChangeOutcome PasswordOutcome { get; set; } = PasswordChangeOutcome.Changed;
    public string PasswordMessage { get; set; } = string.Empty;

    public List<(string Token, string Current, string New, string Confirm)> PasswordChanges { get; } = new();

    public Task<WebAuthReply> WebAuthenticateAsync(string name, string password, string remoteKey, CancellationToken cancellation = default)
    {
        if (Unavailable) { throw new CoreUnavailableException(); }
        Authentications.Add((name, password, remoteKey));
        return Task.FromResult(new WebAuthReply
        {
            Result = AuthenticateResult,
            Token = AuthenticateResult == AuthResult.AuthOk ? IssuedToken : string.Empty,
            PlayerName = name,
        });
    }

    public Task LogoutAsync(string token, CancellationToken cancellation = default)
    {
        LoggedOut.Add(token);
        Sessions.Remove(token);
        return Task.CompletedTask;
    }

    public Task<SessionInfoReply?> GetSessionAsync(string token, CancellationToken cancellation = default)
    {
        if (Unavailable) { throw new CoreUnavailableException(); }
        return Task.FromResult(Sessions.TryGetValue(token, out var session) ? session : null);
    }

    public Task<ChangePasswordReply> ChangePasswordAsync(string token, string currentPassword, string newPassword, string confirmPassword, CancellationToken cancellation = default)
    {
        if (Unavailable) { throw new CoreUnavailableException(); }
        PasswordChanges.Add((token, currentPassword, newPassword, confirmPassword));
        return Task.FromResult(new ChangePasswordReply { Outcome = PasswordOutcome, Message = PasswordMessage });
    }

    public Dictionary<string, OwnPlayerReply> OwnPlayers { get; } = new();
    public List<string> OwnPlayerTokens { get; } = new();
    public bool RefuseOwnPlayer { get; set; }

    public Task<OwnPlayerReply> GetOwnPlayerAsync(string token, CancellationToken cancellation = default)
    {
        if (Unavailable) { throw new CoreUnavailableException(); }
        OwnPlayerTokens.Add(token);
        if (RefuseOwnPlayer || !OwnPlayers.TryGetValue(token, out var own)) { throw new CoreRefusedException(sessionEnded: true); }
        return Task.FromResult(own);
    }
}
