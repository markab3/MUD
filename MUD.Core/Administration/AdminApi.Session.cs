using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core.Components;
using MUD.Core.GameObjects;
using MUD.Core.Generation.Terrains;
using MUD.Core.Modules;
using MUD.Core.Repositories;
using MUD.Core.Repositories.Interfaces;
using MUD.Core.Skills;
using MUD.Data;

namespace MUD.Core.Administration
{
    // Sign-in, sign-out, the signed-in player and the password change.
    public sealed partial class AdminApi
    {
        /// <summary>
        /// Checks the credentials and opens a session. Result is AuthOk (with a token), AuthBadCredentials, AuthRetired (right password, the
        /// character cannot be played), AuthThrottled or AuthTryAgainLater. The throttle is the one telnet uses, keyed by the address the web passes in (D43).
        /// </summary>
        public WebAuthReply WebAuthenticate(WebAuthRequest request)
        {
            string key = request.RemoteKey ?? string.Empty;
            if (_host.IsThrottled(key)) { return new WebAuthReply { Result = AuthResult.AuthThrottled }; }

            WebAuthReply reply;
            string name = request.Name ?? string.Empty;
            string password = request.Password ?? string.Empty;
            bool ran = _host.TryRunOnGameThread(() => Authenticate(name, password), out reply);
            if (!ran) { return new WebAuthReply { Result = AuthResult.AuthTryAgainLater }; }

            // A right password counts as a success for the throttle even for a retired character (the retirement is only shown after the password is right).
            _host.RecordLoginOutcome(key, reply.Result == AuthResult.AuthOk || reply.Result == AuthResult.AuthRetired);
            return reply;
        }

        private WebAuthReply Authenticate(string name, string password)
        {
            string nameKey = PlayerAccounts.Normalize(name);
            Player player = nameKey.Length == 0 ? null : FindByNameKey(nameKey);
            if (player != null)
            {
                // The cached live player can predate a change made elsewhere (the website still writes the database directly until its pages move to this service).
                player.SyncPasswordFromStore();
            }
            if (player == null || string.IsNullOrEmpty(player.Password) || !PasswordsEqual(player.Password, password))
            {
                return new WebAuthReply { Result = AuthResult.AuthBadCredentials };
            }
            if (player.Retired)
            {
                // Only reached with the right password, so this does not reveal anything to someone without it.
                _sessions.RevokeAllFor(player.Id);
                return new WebAuthReply { Result = AuthResult.AuthRetired };
            }
            AdminSession session = _sessions.Issue(player.Id, player.NameKey);
            return new WebAuthReply { Result = AuthResult.AuthOk, Token = session.Token, PlayerName = player.PlayerName, Role = ToContract(RoleOf(player)) };
        }

        /// <summary>Ends the session. Always succeeds, also for a token that is already gone.</summary>
        public Ack Logout(TokenRequest request)
        {
            _sessions.Revoke(request.Token);
            return new Ack { Ok = true };
        }

        /// <summary>The player name and CURRENT role behind the token.</summary>
        public SessionInfoReply GetSession(TokenRequest request)
        {
            Actor actor = Authorize(request.Token, AdminRole.Player);
            return new SessionInfoReply { PlayerName = actor.Player.PlayerName, Role = ToContract(actor.Role) };
        }

        /// <summary>The caller's own record (the player behind the token), read-only and without any credential.</summary>
        public OwnPlayerReply GetOwnPlayer(TokenRequest request)
        {
            Actor actor = Authorize(request.Token, AdminRole.Player);
            Player p = actor.Player;
            return new OwnPlayerReply
            {
                Name = p.PlayerName ?? string.Empty,
                Role = ToContract(actor.Role),
                ShortDescription = p.ShortDescription ?? string.Empty,
                LongDescription = p.LongDescription ?? string.Empty,
                Race = p.Race ?? string.Empty,
                Gender = p.Gender ?? string.Empty,
                Class = p.Class ?? string.Empty,
                Location = p.CurrentLocationId ?? string.Empty
            };
        }

        public ChangePasswordReply ChangePassword(ChangePasswordRequest request)
        {
            return Mutate(request.Token, AdminRole.Player, actor =>
            {
                string current = request.CurrentPassword ?? string.Empty;
                string replacement = request.NewPassword ?? string.Empty;
                Player player = actor.Player;
                player.SyncPasswordFromStore();
                // Wrong current is reported before any rule is revealed.
                if (string.IsNullOrEmpty(player.Password) || !PasswordsEqual(player.Password, current))
                {
                    return new ChangePasswordReply { Outcome = PasswordChangeOutcome.WrongCurrent };
                }
                string rule = PlayerAccounts.ValidatePassword(replacement);
                if (rule != null) { return new ChangePasswordReply { Outcome = PasswordChangeOutcome.Invalid, Message = rule }; }
                if (replacement != (request.ConfirmPassword ?? string.Empty)) { return new ChangePasswordReply { Outcome = PasswordChangeOutcome.Mismatch }; }
                if (PasswordsEqual(current, replacement)) { return new ChangePasswordReply { Outcome = PasswordChangeOutcome.Same }; }
                try
                {
                    return new ChangePasswordReply { Outcome = player.TryChangePassword(replacement) ? PasswordChangeOutcome.Changed : PasswordChangeOutcome.SaveFailed };
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _log("Password change failed (" + ex.GetType().Name + ").");
                    return new ChangePasswordReply { Outcome = PasswordChangeOutcome.SaveFailed };
                }
            });
        }

        // Constant time over the content: both sides are hashed to a fixed length first so length does not leak.
        public static bool PasswordsEqual(string expected, string supplied)
        {
            byte[] a = SHA256.HashData(Encoding.UTF8.GetBytes(expected ?? string.Empty));
            byte[] b = SHA256.HashData(Encoding.UTF8.GetBytes(supplied ?? string.Empty));
            return CryptographicOperations.FixedTimeEquals(a, b);
        }

        private static AdminRole ToContract(AdminRole role)
        {
            return role;
        }
    }
}
