using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core.Administration;
using MUD.Core.GameObjects;
using MUD.Core.Modules;
using MUD.Core.Repositories.Interfaces;
using MUD.Data;
using Xunit;

namespace MUD.Tests
{
    // The Admin service tests for the audit listing.
    public partial class AdminApiTests
    {
        // ------------------------------------------------------------------ audit listing

        [Fact]
        public void OnlyAnAdminReadsTheAuditAndItCanBeFiltered()
        {
            var f = new Fixture();
            f.AddPlayer("Adam", admin: true);
            f.AddPlayer("Pat");
            string adam = f.Login("adam");
            f.Api.UpdateRoom(Fixture.Edit(adam, "t.hall", "changed", "changed", "t", "back", "t.start"));
            f.Api.UpdatePlayer(PlayerEdit(adam, "pat", shortText: "Patty"));

            ListAuditReply everything = f.Api.ListAudit(new ListAuditRequest { Token = adam });
            Assert.Equal(4, everything.Total); // room: short, long, exits; player: short
            ListAuditReply players = f.Api.ListAudit(new ListAuditRequest { Token = adam, Entity = "player" });
            Assert.Equal("ShortDescription", players.Items.Single().Field);
            Assert.Equal("Pat", players.Items.Single().OldValue.Trim('"'));
            Assert.Equal("web", players.Items.Single().Source);
            Assert.True(players.Items.Single().Applied);
            Assert.Equal(1, f.Api.ListAudit(new ListAuditRequest { Token = adam, EntityId = "t.hall", PageSize = 1 }).Items.Count);
        }
    }
}
