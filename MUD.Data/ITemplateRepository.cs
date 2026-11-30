using System.Collections.Generic;

namespace MUD.Data
{
    public interface ITemplateRepository<TModel> : IAuthoredRepository<TModel> where TModel : TemplateEntity
    {
        // Ordered by id (ordinal); area null or empty = all areas.
        IReadOnlyList<TModel> List(string area);

        int CountInArea(string area);
    }
}
