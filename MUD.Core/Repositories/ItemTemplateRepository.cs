using MongoDB.Driver;
using MUD.Core.ItemTemplates;
using MUD.Core.Repositories.Interfaces;
using MUD.Data;

namespace MUD.Core.Repositories
{
    public class ItemTemplateRepository : TemplateRepository<ItemTemplate>, IItemTemplateRepository
    {
        public ItemTemplateRepository(IMongoClient dbClient, WorldSettings settings) : base(dbClient, settings.DatabaseName, "item_template") { }
    }
}
