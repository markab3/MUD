using System.Collections.Generic;

namespace MUD.Data
{
    // The repository of an authored record (see AuthoredEntity). Methods may throw when the database is unreachable; callers decide how to report that.
    public interface IAuthoredRepository<TModel> : IRepository<TModel> where TModel : AuthoredEntity
    {
        // Ordered by id (ordinal).
        IReadOnlyList<TModel> List();

        // Stamps the record with updatedBy and now. False when a record with this id already exists (nothing is written; an existing record is never overwritten).
        // The given object is not changed: the stamp goes on the stored copy.
        bool Insert(TModel model, string updatedBy);

        // Stamps like Insert. False when no record with this id exists (nothing is created).
        bool Replace(TModel model, string updatedBy);

        // False when no record with this id exists.
        bool Delete(string id);
    }
}
