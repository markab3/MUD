using MongoDB.Driver;
using MUD.Core.NpcTemplates;
using MUD.Core.Repositories.Interfaces;
using MUD.Data;

namespace MUD.Core.Repositories
{
    public class NpcTemplateRepository : TemplateRepository<NpcTemplate>, INpcTemplateRepository
    {
        public NpcTemplateRepository(IMongoClient dbClient, WorldSettings settings) : base(dbClient, settings.DatabaseName, "npc_template") { }
    }
}
