using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using MUD.Contracts;
using MUD.Web.Components.Pages;
using MUD.Web.Components.Layout;
using MUD.Web.Components.Shared;
using MUD.Web.Services;
using Xunit;

namespace MUD.Web.Tests;

// Item templates: the gRPC client calls and the fake client (specs/WEB_BLAZOR.md "Item templates").
public class ItemTemplateGrpcClientTests : IAsyncLifetime
{
    private sealed class StandIn : Admin.AdminBase
    {
        public static string? LastArea;

        private static void RequireToken(string token)
        {
            if (token == "stale") { throw new Grpc.Core.RpcException(new Grpc.Core.Status(Grpc.Core.StatusCode.Unauthenticated, "no")); }
            if (token == "low") { throw new Grpc.Core.RpcException(new Grpc.Core.Status(Grpc.Core.StatusCode.PermissionDenied, "no")); }
            if (token == "busy") { throw new Grpc.Core.RpcException(new Grpc.Core.Status(Grpc.Core.StatusCode.Unavailable, "no")); }
        }

        private static ItemTemplateEditReply Answer(string id) => id switch
        {
            "t.taken" => new ItemTemplateEditReply { Result = AdminResult.AlreadyExists, Message = "exists" },
            "t.used" => new ItemTemplateEditReply { Result = AdminResult.Refused, Message = "in use" },
            "t.bad" => new ItemTemplateEditReply { Result = AdminResult.Invalid, Errors = { new FieldError { Field = "Short", Message = "required" } } },
            _ => new ItemTemplateEditReply { Result = AdminResult.Ok, Template = new ItemTemplateRecord { Id = id, Version = 1 } },
        };

        public override Task<ListItemTemplatesReply> ListItemTemplates(ListItemTemplatesRequest request, Grpc.Core.ServerCallContext context)
        {
            RequireToken(request.Token);
            LastArea = request.Area;
            var reply = new ListItemTemplatesReply();
            reply.Templates.Add(new ItemTemplateRecord { Id = "t.a", Area = "t", Short = "a thing", Version = 3 });
            return Task.FromResult(reply);
        }

        public override Task<GetItemTemplateReply> GetItemTemplate(ItemTemplateIdRequest request, Grpc.Core.ServerCallContext context)
        {
            RequireToken(request.Token);
            return Task.FromResult(request.Id == "t.a" ? new GetItemTemplateReply { Found = true, Template = new ItemTemplateRecord { Id = "t.a" } } : new GetItemTemplateReply());
        }

        public override Task<ItemTemplateEditReply> CreateItemTemplate(SaveItemTemplateRequest request, Grpc.Core.ServerCallContext context) { RequireToken(request.Token); return Task.FromResult(Answer(request.Template.Id)); }
        public override Task<ItemTemplateEditReply> UpdateItemTemplate(SaveItemTemplateRequest request, Grpc.Core.ServerCallContext context) { RequireToken(request.Token); return Task.FromResult(Answer(request.Template.Id)); }
        public override Task<ItemTemplateEditReply> DeleteItemTemplate(ItemTemplateIdRequest request, Grpc.Core.ServerCallContext context) { RequireToken(request.Token); return Task.FromResult(Answer(request.Id)); }
    }

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "wi" + Guid.NewGuid().ToString("N").Substring(0, 8));
    private WebApplication? _app;

    private async Task<GrpcItemTemplateClient> Start()
    {
        Directory.CreateDirectory(_directory);
        var socket = Path.Combine(_directory, "f.sock");
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.ListenUnixSocket(socket, o => o.Protocols = Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http2));
        builder.Services.AddGrpc();
        _app = builder.Build();
        _app.MapGrpcService<StandIn>();
        await _app.StartAsync();
        return new GrpcItemTemplateClient(new Admin.AdminClient(CoreSocket.OpenChannel(socket)));
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_app != null) { await _app.StopAsync(); }
        try { Directory.Delete(_directory, true); } catch (Exception) { }
    }

    [Fact]
    public async Task ListGet_PassTheAreaFilter_AndGetOfAnUnknownIdIsNull()
    {
        var client = await Start();
        var listed = Assert.Single(await client.ListItemTemplatesAsync("tok"));
        Assert.Equal(("t.a", "t", "a thing", 3), (listed.Id, listed.Area, listed.Short, listed.Version));
        Assert.Equal(string.Empty, StandIn.LastArea);
        await client.ListItemTemplatesAsync("tok", "t");
        Assert.Equal("t", StandIn.LastArea);
        Assert.Equal("t.a", (await client.GetItemTemplateAsync("tok", "t.a"))!.Id);
        Assert.Null(await client.GetItemTemplateAsync("tok", "t.zz"));
    }

    [Theory]
    [InlineData("t.ok", AdminResult.Ok)]
    [InlineData("t.taken", AdminResult.AlreadyExists)]
    [InlineData("t.used", AdminResult.Refused)]
    [InlineData("t.bad", AdminResult.Invalid)]
    public async Task WriteCalls_ReturnTheReplyResult(string id, AdminResult expected)
    {
        var client = await Start();
        Assert.Equal(expected, (await client.CreateItemTemplateAsync("tok", new ItemTemplateRecord { Id = id })).Result);
        Assert.Equal(expected, (await client.UpdateItemTemplateAsync("tok", new ItemTemplateRecord { Id = id })).Result);
        Assert.Equal(expected, (await client.DeleteItemTemplateAsync("tok", id)).Result);
        var invalid = await client.CreateItemTemplateAsync("tok", new ItemTemplateRecord { Id = "t.bad" });
        Assert.Equal("Short", Assert.Single(invalid.Errors).Field);
    }

    [Fact]
    public async Task RefusalsAreMapped_AndAnUnreachableCoreIsUnavailable()
    {
        var client = await Start();
        Assert.True((await Assert.ThrowsAsync<CoreRefusedException>(() => client.ListItemTemplatesAsync("stale"))).SessionEnded);
        Assert.False((await Assert.ThrowsAsync<CoreRefusedException>(() => client.GetItemTemplateAsync("low", "t.a"))).SessionEnded);
        await Assert.ThrowsAsync<CoreUnavailableException>(() => client.DeleteItemTemplateAsync("busy", "x"));
        var dead = new GrpcItemTemplateClient(new Admin.AdminClient(CoreSocket.OpenChannel(Path.Combine(_directory, "nothing.sock"))));
        await Assert.ThrowsAsync<CoreUnavailableException>(() => dead.ListItemTemplatesAsync("tok"));
        await Assert.ThrowsAsync<CoreUnavailableException>(() => dead.CreateItemTemplateAsync("tok", new ItemTemplateRecord { Id = "x" }));
    }
}

public class FakeItemTemplateClientTests
{
    [Fact]
    public async Task TheFakeStoresListsGetsAndRemoves_AndRecordsTheToken()
    {
        var core = new FakeItemTemplateClient().AddItemTemplate("a.one").AddItemTemplate("b.two");
        Assert.Equal(new[] { "a.one", "b.two" }, (await core.ListItemTemplatesAsync("tok")).Select(i => i.Id));
        Assert.Equal(new[] { "b.two" }, (await core.ListItemTemplatesAsync("tok", "b")).Select(i => i.Id));
        Assert.Equal("a.one", (await core.GetItemTemplateAsync("tok", "a.one"))!.Id);
        Assert.Null(await core.GetItemTemplateAsync("tok", "zz"));
        Assert.Equal(AdminResult.Ok, (await core.CreateItemTemplateAsync("tok", new ItemTemplateRecord { Id = "c.new" })).Result);
        var update = await core.UpdateItemTemplateAsync("tok", new ItemTemplateRecord { Id = "c.new", Short = "x" });
        Assert.Equal(2, update.Template.Version);
        Assert.Equal(AdminResult.Ok, (await core.UpdateItemTemplateAsync("tok", new ItemTemplateRecord { Id = "d.fresh" })).Result);
        Assert.Equal(AdminResult.Ok, (await core.DeleteItemTemplateAsync("tok", "a.one")).Result);
        Assert.DoesNotContain("a.one", core.ItemTemplates.Keys);
        Assert.All(core.ItemTemplateTokens, t => Assert.Equal("tok", t));
    }

    [Theory]
    [InlineData(AdminResult.Invalid)]
    [InlineData(AdminResult.Refused)]
    public async Task ANonOkResult_ChangesNothing(AdminResult result)
    {
        var core = new FakeItemTemplateClient { ItemTemplateResult = result, ItemTemplateMessage = "fixed" }.AddItemTemplate("a.keep");
        Assert.Equal("fixed", (await core.DeleteItemTemplateAsync("tok", "a.keep")).Message);
        Assert.Single(core.ItemTemplates);
        Assert.Equal(result, (await core.CreateItemTemplateAsync("tok", new ItemTemplateRecord { Id = "a.n" })).Result);
        Assert.False(core.ItemTemplates.ContainsKey("a.n"));
        Assert.Equal(result, (await core.UpdateItemTemplateAsync("tok", new ItemTemplateRecord { Id = "a.keep" })).Result);
    }

    [Fact]
    public async Task UnavailableAndRefusedAreRaisedByEveryCall()
    {
        var down = new FakeItemTemplateClient { Unavailable = true };
        await Assert.ThrowsAsync<CoreUnavailableException>(() => down.ListItemTemplatesAsync("tok"));
        var refusing = new FakeItemTemplateClient { RefuseItemTemplateCalls = true };
        await Assert.ThrowsAsync<CoreRefusedException>(() => refusing.GetItemTemplateAsync("tok", "a"));
    }
}
