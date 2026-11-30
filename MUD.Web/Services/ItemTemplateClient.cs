using Grpc.Core;
using MUD.Contracts;

namespace MUD.Web.Services;

// Item templates (creator or admin).
public interface IItemTemplateClient
{
    // Item templates (creator or admin; specs/ADMIN_API.md "Item templates"). Same exceptions as the room calls. List takes an optional area
    // (null or empty = all). Get returns null for an unknown id. Create, update and delete answer in the reply's result (Ok, NoChange, Invalid,
    // NotFound, AlreadyExists, Refused, AuditFailed, Failed). The id never changes; core owns the version.
    Task<IReadOnlyList<ItemTemplateRecord>> ListItemTemplatesAsync(string token, string? area = null, CancellationToken cancellation = default);

    Task<ItemTemplateRecord?> GetItemTemplateAsync(string token, string id, CancellationToken cancellation = default);

    Task<ItemTemplateEditReply> CreateItemTemplateAsync(string token, ItemTemplateRecord template, CancellationToken cancellation = default);

    Task<ItemTemplateEditReply> UpdateItemTemplateAsync(string token, ItemTemplateRecord template, CancellationToken cancellation = default);

    Task<ItemTemplateEditReply> DeleteItemTemplateAsync(string token, string id, CancellationToken cancellation = default);

    // The stored search rewards that were copied from a template, with the version copied and whether it is behind the template's current
    // version (read-only; creator or admin). Empty for an unknown id.
    Task<ListItemTemplateReferencesReply> ListItemTemplateReferencesAsync(string token, string id, CancellationToken cancellation = default);
}

public sealed class GrpcItemTemplateClient : GrpcCoreClient, IItemTemplateClient
{
    public GrpcItemTemplateClient(Admin.AdminClient client) : base(client) { }

    public async Task<IReadOnlyList<ItemTemplateRecord>> ListItemTemplatesAsync(string token, string? area = null, CancellationToken cancellation = default) =>
        (await Call(() => _client.ListItemTemplatesAsync(new ListItemTemplatesRequest { Token = token ?? string.Empty, Area = area ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation))).Templates.ToList();

    public async Task<ItemTemplateRecord?> GetItemTemplateAsync(string token, string id, CancellationToken cancellation = default)
    {
        var reply = await Call(() => _client.GetItemTemplateAsync(new ItemTemplateIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));
        return reply.Found ? reply.Template : null;
    }

    public Task<ItemTemplateEditReply> CreateItemTemplateAsync(string token, ItemTemplateRecord template, CancellationToken cancellation = default) =>
        Call(() => _client.CreateItemTemplateAsync(new SaveItemTemplateRequest { Token = token ?? string.Empty, Template = template }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<ItemTemplateEditReply> UpdateItemTemplateAsync(string token, ItemTemplateRecord template, CancellationToken cancellation = default) =>
        Call(() => _client.UpdateItemTemplateAsync(new SaveItemTemplateRequest { Token = token ?? string.Empty, Template = template }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<ItemTemplateEditReply> DeleteItemTemplateAsync(string token, string id, CancellationToken cancellation = default) =>
        Call(() => _client.DeleteItemTemplateAsync(new ItemTemplateIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));

    public Task<ListItemTemplateReferencesReply> ListItemTemplateReferencesAsync(string token, string id, CancellationToken cancellation = default) =>
        Call(() => _client.ListItemTemplateReferencesAsync(new ItemTemplateIdRequest { Token = token ?? string.Empty, Id = id ?? string.Empty }, deadline: Deadline(), cancellationToken: cancellation));
}
