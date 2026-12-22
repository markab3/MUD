using MUD.Contracts;
using MUD.Web.Services;

namespace MUD.Web.Tests;

// A fake of core's room calls and the area export. It keeps the rooms it is given, answers edits with the reply a test sets and records what the web sent.
public class FakeRoomClient : IRoomClient
{
    public bool Unavailable { get; set; }

    public Dictionary<string, RoomDetail> Rooms { get; } = new();
    public bool RefuseRoomCalls { get; set; }
    public bool RefuseBecauseSessionEnded { get; set; }
    public AdminResult RoomEditResult { get; set; } = AdminResult.Ok;
    public string RoomEditMessage { get; set; } = string.Empty;
    public List<FieldError> RoomEditErrors { get; } = new();
    public List<RoomEditRequest> RoomCreates { get; } = new();
    public List<RoomEditRequest> RoomUpdates { get; } = new();
    public List<string> RoomDeletes { get; } = new();
    public List<string> RoomTokens { get; } = new();

    public FakeRoomClient AddRoom(string key, string area = "t", int? x = 0, int? y = 0, int? z = 0, params (string Dir, string To)[] exits)
    {
        var room = new RoomDetail { Key = key, ShortDescription = "short " + key, LongDescription = "long " + key, Area = area, Light = 120, Kind = "room" };
        if (x.HasValue) { room.X = x.Value; }
        if (y.HasValue) { room.Y = y.Value; }
        if (z.HasValue) { room.Z = z.Value; }
        room.Exits.AddRange(exits.Select(e => new RoomExit { Name = e.Dir, To = e.To }));
        Rooms[key] = room;
        return this;
    }

    private void CheckRoomCall(string token)
    {
        if (Unavailable) { throw new CoreUnavailableException(); }
        RoomTokens.Add(token);
        if (RefuseRoomCalls) { throw new CoreRefusedException(RefuseBecauseSessionEnded); }
    }

    private RoomEditReply EditReply(RoomDetail? room)
    {
        var reply = new RoomEditReply { Result = RoomEditResult, Message = RoomEditMessage };
        reply.Errors.AddRange(RoomEditErrors);
        if (room != null) { reply.Room = room; }
        return reply;
    }

    public Task<IReadOnlyList<RoomDetail>> ListRoomsAsync(string token, CancellationToken cancellation = default)
    {
        CheckRoomCall(token);
        return Task.FromResult<IReadOnlyList<RoomDetail>>(Rooms.Values.ToList());
    }

    public Task<RoomDetail?> GetRoomAsync(string token, string key, CancellationToken cancellation = default)
    {
        CheckRoomCall(token);
        return Task.FromResult(Rooms.TryGetValue(key, out var room) ? room : null);
    }

    public Task<RoomEditReply> CreateRoomAsync(string token, RoomEditRequest request, CancellationToken cancellation = default)
    {
        CheckRoomCall(token);
        RoomCreates.Add(request);
        return Task.FromResult(EditReply(null));
    }

    public Task<RoomEditReply> UpdateRoomAsync(string token, RoomEditRequest request, CancellationToken cancellation = default)
    {
        CheckRoomCall(token);
        RoomUpdates.Add(request);
        RoomDetail? current = null;
        if (RoomEditResult == AdminResult.Ok && Rooms.TryGetValue(request.Key, out var existing))
        {
            // What core would answer: the room as it is after the edit.
            current = existing.Clone();
            current.ShortDescription = request.ShortDescription;
            current.LongDescription = request.LongDescription;
            current.Area = request.Area;
            // What core does: each of these four changes only when the caller sent it.
            if (request.HasNightDescription) { current.NightDescription = request.NightDescription; }
            if (request.HasOutside) { current.Outside = request.Outside; }
            if (request.HasLight) { current.Light = request.Light; }
            if (request.HasSunsetMessage) { current.SunsetMessage = request.SunsetMessage; }
            if (request.HasSunriseMessage) { current.SunriseMessage = request.SunriseMessage; }
            current.ClearX(); current.ClearY(); current.ClearZ();
            if (request.HasX) { current.X = request.X; }
            if (request.HasY) { current.Y = request.Y; }
            if (request.HasZ) { current.Z = request.Z; }
            current.Exits.Clear();
            current.Exits.AddRange(request.Exits);
            // Behaviors and searches are read-only: an edit never changes them (they stay as cloned from the stored room).
            // What core does: Features change only when the caller says it sent them (features_present).
            if (request.FeaturesPresent)
            {
                current.Features.Clear();
                current.Features.AddRange(request.Features);
            }
            // The shop changes only when the caller says it sent it (shop_set), as in core.
            // What core does: the kind changes when the caller sent it, and a room that is not a shop has no shop part.
            if (request.HasKind) { current.Kind = request.Kind; }
            if (request.ShopSet) { current.Shop = request.Shop?.Clone(); }
            if (current.Kind != "shop") { current.Shop = null; }
            // Behaviors change only when the caller says it sent them (behaviors_set), as in core.
            if (request.BehaviorsSet)
            {
                current.Behaviors.Clear();
                // Core stores the config as a document and answers it as compact JSON ("{}" when empty).
                foreach (var b in request.Behaviors)
                {
                    var stored = b.Clone();
                    stored.ConfigJson = string.IsNullOrWhiteSpace(b.ConfigJson) ? "{}" : System.Text.Json.Nodes.JsonNode.Parse(b.ConfigJson)!.ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
                    current.Behaviors.Add(stored);
                }
            }
            Rooms[request.Key] = current;
        }
        else if (Rooms.TryGetValue(request.Key, out var unchanged))
        {
            current = unchanged;
        }
        return Task.FromResult(EditReply(current));
    }

    public Task<RoomEditReply> DeleteRoomAsync(string token, string key, CancellationToken cancellation = default)
    {
        CheckRoomCall(token);
        RoomDeletes.Add(key);
        if (RoomEditResult == AdminResult.Ok) { Rooms.Remove(key); }
        return Task.FromResult(EditReply(null));
    }

    public List<(string Key, string Area, string Local)> RoomMoves { get; } = new();

    public Task<RoomEditReply> MoveRoomAsync(string token, string key, string newArea, string newLocalKey, CancellationToken cancellation = default)
    {
        CheckRoomCall(token);
        RoomMoves.Add((key, newArea, newLocalKey));
        if (RoomEditResult == AdminResult.Ok && Rooms.Remove(key, out var room))
        {
            room.Key = newArea + "." + newLocalKey;
            room.Area = newArea;
            Rooms[room.Key] = room;
            return Task.FromResult(EditReply(room));
        }
        return Task.FromResult(EditReply(null));
    }

    public List<(string Token, string Area)> ExportCalls { get; } = new();
    public ExportAreaReply ExportResult { get; set; } = new ExportAreaReply { Found = true, Yaml = "area:\n  prefix: a1\n", RoomCount = 2 };

    public Task<ExportAreaReply> ExportAreaAsync(string token, string area, CancellationToken cancellation = default)
    {
        ExportCalls.Add((token, area));
        if (Unavailable) { throw new CoreUnavailableException(); }
        if (RefuseRoomCalls) { throw new CoreRefusedException(RefuseBecauseSessionEnded); }
        return Task.FromResult(ExportResult);
    }
}
