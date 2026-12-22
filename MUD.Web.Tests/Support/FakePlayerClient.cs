using MUD.Contracts;
using MUD.Web.Services;

namespace MUD.Web.Tests;

// A fake of core's player calls. It keeps the players it is given and answers an edit with the reply a test sets; it records what the web sent.
public class FakePlayerClient : IPlayerClient
{
    public bool Unavailable { get; set; }
    public bool RefuseBecauseSessionEnded { get; set; }

    public Dictionary<string, PlayerDetail> Players { get; } = new();
    public AdminResult PlayerEditResult { get; set; } = AdminResult.Ok;
    public List<FieldError> PlayerEditErrors { get; } = new();
    public List<UpdatePlayerRequest> PlayerUpdates { get; } = new();
    public List<string> PlayerTokens { get; } = new();
    public List<(string Filter, bool Descending, int Page, int PageSize)> PlayerListCalls { get; } = new();
    public bool RefusePlayerCalls { get; set; }

    public FakePlayerClient AddPlayer(string name, AdminRole role = AdminRole.Player, bool retired = false)
    {
        var key = name.ToLowerInvariant();
        Players[key] = new PlayerDetail
        {
            NameKey = key, Name = name, ShortDescription = name, LongDescription = "tall", Race = "human", Gender = "female", Class = "fighter",
            Retired = retired, Role = role,
        };
        return this;
    }

    private void CheckPlayerCall(string token)
    {
        if (Unavailable) { throw new CoreUnavailableException(); }
        PlayerTokens.Add(token);
        if (RefusePlayerCalls) { throw new CoreRefusedException(RefuseBecauseSessionEnded); }
    }

    public Task<ListPlayersReply> ListPlayersAsync(string token, string nameFilter, bool descending, int page, int pageSize, CancellationToken cancellation = default)
    {
        CheckPlayerCall(token);
        PlayerListCalls.Add((nameFilter, descending, page, pageSize));
        var all = Players.Values
            .Where(p => string.IsNullOrWhiteSpace(nameFilter) || p.Name.Contains(nameFilter.Trim(), StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p.NameKey, StringComparer.Ordinal).ToList();
        if (descending) { all.Reverse(); }
        var reply = new ListPlayersReply { Total = all.Count, Page = page, PageSize = pageSize };
        reply.Items.AddRange(all.Skip((page - 1) * pageSize).Take(pageSize).Select(p => new PlayerSummary
        {
            NameKey = p.NameKey, Name = p.Name, Race = p.Race, Class = p.Class, Gender = p.Gender, Location = "t.hall", Role = p.Role, Retired = p.Retired,
        }));
        return Task.FromResult(reply);
    }

    public Task<PlayerDetail?> GetPlayerAsync(string token, string nameKey, CancellationToken cancellation = default)
    {
        CheckPlayerCall(token);
        return Task.FromResult(Players.TryGetValue(nameKey, out var player) ? player : null);
    }

    public Task<UpdatePlayerReply> UpdatePlayerAsync(string token, UpdatePlayerRequest request, CancellationToken cancellation = default)
    {
        CheckPlayerCall(token);
        PlayerUpdates.Add(request);
        var reply = new UpdatePlayerReply { Result = PlayerEditResult };
        reply.Errors.AddRange(PlayerEditErrors);
        if (Players.TryGetValue(request.NameKey, out var existing))
        {
            var current = existing.Clone();
            if (PlayerEditResult == AdminResult.Ok)
            {
                current.ShortDescription = request.ShortDescription;
                current.LongDescription = request.LongDescription;
                current.Race = request.Race;
                current.Gender = request.Gender;
                current.Class = request.Class;
                current.Guild = request.Guild;
                if (request.HasCoins) { current.Coins = request.Coins; }
                current.KnownCommands.Clear();
                current.KnownCommands.AddRange(request.KnownCommands);
                foreach (var setting in request.Skills)
                {
                    var have = current.Skills.FirstOrDefault(s => s.Key == setting.Key);
                    if (have == null) { current.Skills.Add(new PlayerSkill { Key = setting.Key, Level = int.Parse(setting.Level) }); }
                    else { have.Level = int.Parse(setting.Level); }
                }
                // Core lists the skills in the order of the game's skill list.
                var ordered = current.Skills.OrderBy(s => MUD.Core.Skills.Skill.All.ToList().FindIndex(k => k.Key == s.Key)).ToList();
                current.Skills.Clear();
                current.Skills.AddRange(ordered);
                if (request.HasRetired) { current.Retired = request.Retired; }
                if (request.HasRole) { current.Role = request.Role; }
                Players[request.NameKey] = current;
            }
            reply.Player = current;
        }
        return Task.FromResult(reply);
    }
}
