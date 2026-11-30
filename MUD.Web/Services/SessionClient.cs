using Grpc.Core;
using MUD.Contracts;

namespace MUD.Web.Services;

// Sign-in, session and the signed-in player's own record: the Admin service on frontends.sock (D22, D31). Passwords are passed through and never logged.
public interface ISessionClient
{
    Task<WebAuthReply> WebAuthenticateAsync(string name, string password, string remoteKey, CancellationToken cancellation = default);

    // Always succeeds from the caller's point of view, also for a token that is already gone or when core is not reachable.
    Task LogoutAsync(string token, CancellationToken cancellation = default);

    // The player name and CURRENT role behind the token, or null when the token is unknown, revoked, or its player is retired or gone.
    // Throws CoreUnavailableException when core could not answer.
    Task<SessionInfoReply?> GetSessionAsync(string token, CancellationToken cancellation = default);

    Task<ChangePasswordReply> ChangePasswordAsync(string token, string currentPassword, string newPassword, string confirmPassword, CancellationToken cancellation = default);

    // The signed-in player's own record (any role); core picks the player from the token, so only the caller's own data comes back.
    // Throws CoreUnavailableException when core could not answer and CoreRefusedException when it refused the token.
    Task<OwnPlayerReply> GetOwnPlayerAsync(string token, CancellationToken cancellation = default);
}

public sealed class GrpcSessionClient : GrpcCoreClient, ISessionClient
{
    public GrpcSessionClient(Admin.AdminClient client) : base(client) { }

    public async Task<WebAuthReply> WebAuthenticateAsync(string name, string password, string remoteKey, CancellationToken cancellation = default)
    {
        try
        {
            return await _client.WebAuthenticateAsync(
                new WebAuthRequest { Name = name ?? string.Empty, Password = password ?? string.Empty, RemoteKey = remoteKey ?? string.Empty },
                deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation);
        }
        catch (RpcException)
        {
            throw new CoreUnavailableException();
        }
    }

    public async Task LogoutAsync(string token, CancellationToken cancellation = default)
    {
        if (string.IsNullOrEmpty(token)) { return; }
        try { await _client.LogoutAsync(new TokenRequest { Token = token }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation); }
        catch (RpcException) { /* Logout always succeeds for the user; a session core cannot be told about ends when core restarts. */ }
    }

    public async Task<SessionInfoReply?> GetSessionAsync(string token, CancellationToken cancellation = default)
    {
        if (string.IsNullOrEmpty(token)) { return null; }
        try
        {
            return await _client.GetSessionAsync(new TokenRequest { Token = token }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation);
        }
        catch (RpcException ex) when (ex.StatusCode is StatusCode.Unauthenticated or StatusCode.PermissionDenied)
        {
            return null;
        }
        catch (RpcException)
        {
            throw new CoreUnavailableException();
        }
    }

    public async Task<ChangePasswordReply> ChangePasswordAsync(string token, string currentPassword, string newPassword, string confirmPassword, CancellationToken cancellation = default)
    {
        try
        {
            return await _client.ChangePasswordAsync(
                new ChangePasswordRequest
                {
                    Token = token ?? string.Empty,
                    CurrentPassword = currentPassword ?? string.Empty,
                    NewPassword = newPassword ?? string.Empty,
                    ConfirmPassword = confirmPassword ?? string.Empty,
                },
                deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation);
        }
        catch (RpcException)
        {
            throw new CoreUnavailableException();
        }
    }

    public Task<OwnPlayerReply> GetOwnPlayerAsync(string token, CancellationToken cancellation = default) =>
        Call(() => _client.GetOwnPlayerAsync(new TokenRequest { Token = token ?? string.Empty }, deadline: DateTime.UtcNow + CallDeadline, cancellationToken: cancellation));
}
