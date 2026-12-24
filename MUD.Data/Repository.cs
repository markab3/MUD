using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using MongoDB.Driver;

namespace MUD.Data
{
    // Thread safety: every access to the model cache and every collection call happens under _sync, so the
    // cache cannot be corrupted and an id always maps to exactly one live instance. The lock is held across
    // the Mongo round trip on purpose (simple, keeps cache and DB in step). The live model objects themselves
    // are NOT locked: game logic mutates them only on the single game thread (specs/GAME_LOOP.md). The game
    // thread and the persistence worker both use this class, which is why the lock stays.
    //
    // Persistence hands every mutation to the persistence worker straight away as a snapshot (ISnapshotRepository);
    // Update / UpdateFields remain for code that runs before the game thread exists. See specs/RUNTIME_STATE.md.
    public abstract class Repository<TModel> : IRepository<TModel>, ISnapshotRepository where TModel : Entity
    {
        private readonly object _sync = new object();

        private IMongoCollection<TModel> _collection;

        // Never evicted (except on Delete): the cached instance IS the live game object (rooms hold occupants).
        private Dictionary<string, TModel> _modelCache; // This is helpful for anything other than searches.. womp womp.

        // False: nothing is kept in the model cache; every Get/GetAll/Search reads the collection and returns a fresh instance.
        // For authored records that are plain data and not live game objects (see AuthoredRepository).
        protected virtual bool UsesCache { get { return true; } }

        public Repository(IMongoClient dbClient, string databaseName, string collectionName)
        {
            var database = dbClient.GetDatabase(databaseName);
            _collection = database.GetCollection<TModel>(collectionName);
            _modelCache = new Dictionary<string, TModel>();
        }

        public void Insert(TModel model)
        {
            if (string.IsNullOrWhiteSpace(model.Id))
            {
                throw new ArgumentException("Entity must have an Id before it can be inserted.", nameof(model));
            }

            lock (_sync)
            {
                try
                {
                    _collection.InsertOne(model);
                }
                catch (Exception ex) when (DuplicateKeyException.IsDuplicateKey(ex))
                {
                    throw new DuplicateKeyException(ex);
                }

                if (UsesCache && !_modelCache.ContainsKey(model.Id))
                {
                    _modelCache.Add(model.Id, model);
                }
            }
        }

        // Replaces the stored document of an existing entity and never creates one (Update upserts). False when no document has this id.
        protected bool ReplaceExisting(TModel model)
        {
            if (string.IsNullOrWhiteSpace(model.Id)) { return false; }

            lock (_sync)
            {
                var result = _collection.ReplaceOne<TModel>((m => m.Id == model.Id), model);
                _modelCache.Remove(model.Id);
                return result != null && result.IsAcknowledged && result.MatchedCount > 0;
            }
        }

        public bool Update(TModel model)
        {
            if (string.IsNullOrWhiteSpace(model.Id)) { return false; }

            lock (_sync)
            {
                // Entities always carry an Id (generated or authored key), so a first save arrives here too: upsert.
                ReplaceOneResult result;
                try
                {
                    result = _collection.ReplaceOne<TModel>((m => m.Id == model.Id), model, new ReplaceOptions { IsUpsert = true });
                }
                catch (Exception ex) when (DuplicateKeyException.IsDuplicateKey(ex))
                {
                    throw new DuplicateKeyException(ex);
                }
                // Not ModifiedCount: saving an unchanged document modifies nothing but still succeeds.
                var success = (result != null && result.IsAcknowledged && (result.MatchedCount == 1 || result.UpsertedId != null));

                if (success && UsesCache && !_modelCache.ContainsKey(model.Id))
                {
                    _modelCache.Add(model.Id, model);
                }

                return success;
            }
        }

        // Write-through of runtime state: $set only the given top-level fields of an existing document.
        // Unlike Update this never replaces the document, so fields written by the importer are never
        // overwritten with a stale in-memory copy. Returns false when the document does not exist.
        // The cache is not touched: the live object is the source of the values.
        // Idempotent: creating an index that already exists with the same definition is a no-op.
        // Documents where the field is missing, null or not a string are left out of the index (partial index),
        // so unkeyed legacy records never collide with each other. Throws if the server refuses the index.
        protected void CreateUniqueStringIndex(string fieldName, string indexName)
        {
            var options = new CreateIndexOptions<TModel>
            {
                Unique = true,
                Name = indexName,
                PartialFilterExpression = new MongoDB.Bson.BsonDocument(fieldName, new MongoDB.Bson.BsonDocument("$type", "string"))
            };
            lock (_sync)
            {
                _collection.Indexes.CreateOne(new CreateIndexModel<TModel>(new MongoDB.Bson.BsonDocument(fieldName, 1), options));
            }
        }

        public bool UpdateFields(string id, MongoDB.Bson.BsonDocument set)
        {
            return UpdateFields(id, set, null);
        }

        public bool UpdateFields(string id, MongoDB.Bson.BsonDocument set, IEnumerable<string> unset)
        {
            if (string.IsNullOrWhiteSpace(id) || set == null) { return false; }
            var unsetNames = unset == null ? new List<string>() : unset.ToList();
            if (set.ElementCount == 0 && unsetNames.Count == 0) { return false; }

            lock (_sync)
            {
                var update = new MongoDB.Bson.BsonDocument();
                if (set.ElementCount > 0) { update["$set"] = set; }
                if (unsetNames.Count > 0)
                {
                    var unsetDocument = new MongoDB.Bson.BsonDocument();
                    foreach (string name in unsetNames) { unsetDocument[name] = 1; }
                    update["$unset"] = unsetDocument;
                }
                var result = RawCollection.UpdateOne(new MongoDB.Bson.BsonDocument("_id", id), new BsonDocumentUpdateDefinition<MongoDB.Bson.BsonDocument>(update));
                return result != null && result.IsAcknowledged && result.MatchedCount == 1;
            }
        }

        // ---- ISnapshotRepository: used by the persistence worker; never touches the model cache ----

        public string CollectionName
        {
            get { return _collection.CollectionNamespace.CollectionName; }
        }

        public IPersistSink Sink { get; set; }

        public bool ReplaceDocument(string id, MongoDB.Bson.BsonDocument document)
        {
            if (string.IsNullOrWhiteSpace(id) || document == null) { return false; }

            lock (_sync)
            {
                ReplaceOneResult result;
                try
                {
                    result = RawCollection.ReplaceOne(new MongoDB.Bson.BsonDocument("_id", id), document, new ReplaceOptions { IsUpsert = true });
                }
                catch (Exception ex) when (DuplicateKeyException.IsDuplicateKey(ex))
                {
                    throw new DuplicateKeyException(ex);
                }
                // Same success rule as Update: an unchanged document modifies nothing but still succeeds.
                return result != null && result.IsAcknowledged && (result.MatchedCount == 1 || result.UpsertedId != null);
            }
        }

        public bool SetFields(string id, MongoDB.Bson.BsonDocument set, IEnumerable<string> unset)
        {
            return UpdateFields(id, set, unset);
        }

        public List<string> CachedIds()
        {
            lock (_sync)
            {
                return _modelCache.Keys.ToList();
            }
        }

        public void Evict(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) { return; }
            lock (_sync)
            {
                _modelCache.Remove(id);
            }
        }

        public bool Delete(TModel model)
        {
            return DeleteById(model.Id);
        }

        protected bool DeleteById(string id)
        {
            lock (_sync)
            {
                var result = _collection.DeleteOne<TModel>((m => m.Id == id));
                var success = (result != null && result.DeletedCount == 1);

                if (success && _modelCache.ContainsKey(id))
                {
                    _modelCache.Remove(id);
                }

                return success;
            }
        }

        public TModel Get(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) { return null; }

            lock (_sync)
            {
                if (!UsesCache)
                {
                    return _collection.Find<TModel>((m => m.Id == id)).FirstOrDefault();
                }

                TModel cached;
                if (_modelCache.TryGetValue(id, out cached))
                {
                    return cached;
                }

                var foundModel = _collection.Find<TModel>((m => m.Id == id)).FirstOrDefault();
                if (foundModel != null)
                {
                    _modelCache[foundModel.Id] = foundModel;
                }

                return foundModel;
            }
        }

        public IEnumerable<TModel> GetAll()
        {
            lock (_sync)
            {
                return Resolve(_collection.Find<TModel>(FilterDefinition<TModel>.Empty).ToList());
            }
        }

        public IEnumerable<TModel> Search(Expression<Func<TModel, bool>> matchExpression)
        {
            lock (_sync)
            {
                return Resolve(_collection.Find<TModel>(matchExpression).ToList());
            }
        }

        // Caller holds _sync. Query results are materialised inside the lock and mapped onto the cached live
        // instances, so a query never hands out a second copy of an object that is already live (whose
        // in-game changes would then be lost) and never enumerates a cursor outside the lock.
        private List<TModel> Resolve(List<TModel> found)
        {
            if (!UsesCache) { return found; }

            var resolved = new List<TModel>(found.Count);
            foreach (TModel currentModel in found)
            {
                TModel live;
                if (!_modelCache.TryGetValue(currentModel.Id, out live))
                {
                    live = currentModel;
                    _modelCache.Add(live.Id, live);
                }
                resolved.Add(live);
            }
            return resolved;
        }

        // Appends several new entities in one write. Throws when the database refuses them (no partial-success reporting: audit-first callers refuse the edit).
        protected void InsertMany(IEnumerable<TModel> models)
        {
            var list = models.ToList();
            if (list.Count == 0) { return; }
            lock (_sync)
            {
                _collection.InsertMany(list);
            }
        }

        // $set/$inc update of every document matching the raw filter (append-only collections that mark outcomes on existing rows).
        protected void UpdateMany(MongoDB.Bson.BsonDocument filter, MongoDB.Bson.BsonDocument update)
        {
            lock (_sync)
            {
                RawCollection.UpdateMany(filter, new BsonDocumentUpdateDefinition<MongoDB.Bson.BsonDocument>(update));
            }
        }

        // Read-only listings of stored documents (never mapped to entities, never cached, so a listing does not make dead rooms or players live).
        // Projection is an inclusion projection naming the fields to read; null reads whole documents.
        protected List<MongoDB.Bson.BsonDocument> FindDocuments(MongoDB.Bson.BsonDocument filter, MongoDB.Bson.BsonDocument projection)
        {
            lock (_sync)
            {
                var find = RawCollection.Find(filter);
                if (projection != null) { find = find.Project(projection); }
                return find.ToList();
            }
        }

        // One page of FindDocuments, sorted. total is the count of all documents matching the filter.
        protected List<MongoDB.Bson.BsonDocument> FindDocumentsPage(MongoDB.Bson.BsonDocument filter, MongoDB.Bson.BsonDocument projection, MongoDB.Bson.BsonDocument sort, int skip, int limit, out int total)
        {
            lock (_sync)
            {
                total = (int)RawCollection.CountDocuments(filter);
                return RawCollection.Find(filter).Project(projection).Sort(sort).Skip(skip).Limit(limit).ToList();
            }
        }

        protected int CountDocuments(MongoDB.Bson.BsonDocument filter)
        {
            lock (_sync)
            {
                return (int)RawCollection.CountDocuments(filter);
            }
        }

        // Non-unique ascending index on one field. Idempotent.
        protected void CreateAscendingIndex(string fieldName)
        {
            lock (_sync)
            {
                _collection.Indexes.CreateOne(new CreateIndexModel<TModel>(new MongoDB.Bson.BsonDocument(fieldName, 1)));
            }
        }

        // Atomic $inc of an integer field of an existing document; returns the new value. Throws when the document does not exist.
        protected int IncrementField(string id, string fieldName)
        {
            lock (_sync)
            {
                var document = RawCollection.FindOneAndUpdate(new MongoDB.Bson.BsonDocument("_id", id),
                    new MongoDB.Bson.BsonDocument("$inc", new MongoDB.Bson.BsonDocument(fieldName, 1)),
                    new FindOneAndUpdateOptions<MongoDB.Bson.BsonDocument> { ReturnDocument = ReturnDocument.After });
                if (document == null) { throw new InvalidOperationException("No document with id '" + id + "' in " + CollectionName + "."); }
                return document[fieldName].ToInt32();
            }
        }

        // One page of the documents matching the filter, in the given order, mapped to entities (never cached: for append-only collections).
        protected List<TModel> FindPage(FilterDefinition<TModel> filter, SortDefinition<TModel> sort, int skip, int limit, out int total)
        {
            lock (_sync)
            {
                total = (int)_collection.CountDocuments(filter);
                return _collection.Find(filter).Sort(sort).Skip(skip).Limit(limit).ToList();
            }
        }

        protected IMongoCollection<MongoDB.Bson.BsonDocument> RawCollection
        {
            get { return _collection.Database.GetCollection<MongoDB.Bson.BsonDocument>(_collection.CollectionNamespace.CollectionName); }
        }

        public MongoDB.Bson.BsonDocument GetRawDocument(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) { return null; }
            lock (_sync)
            {
                return RawCollection.Find(new MongoDB.Bson.BsonDocument("_id", id)).FirstOrDefault();
            }
        }

        public List<string> GetIdsByField(string fieldName, string value)
        {
            lock (_sync)
            {
                return RawCollection.Find(new MongoDB.Bson.BsonDocument(fieldName, value))
                    .Project(new MongoDB.Bson.BsonDocument("_id", 1))
                    .ToList()
                    .Select(d => d["_id"].AsString)
                    .ToList();
            }
        }

        public void UpsertFields(string id, MongoDB.Bson.BsonDocument set, MongoDB.Bson.BsonDocument setOnInsert)
        {
            if (string.IsNullOrWhiteSpace(id)) { throw new ArgumentException("An id is required.", nameof(id)); }

            var update = new MongoDB.Bson.BsonDocument();
            if (set != null && set.ElementCount > 0) { update["$set"] = set; }
            if (setOnInsert != null && setOnInsert.ElementCount > 0) { update["$setOnInsert"] = setOnInsert; }
            if (update.ElementCount == 0) { return; }

            lock (_sync)
            {
                RawCollection.UpdateOne(new MongoDB.Bson.BsonDocument("_id", id), new BsonDocumentUpdateDefinition<MongoDB.Bson.BsonDocument>(update), new UpdateOptions { IsUpsert = true });

                // Never leave a stale live object behind: a later whole-document save of it would undo this write.
                TModel cached;
                if (_modelCache.TryGetValue(id, out cached))
                {
                    var fresh = _collection.Find<TModel>((m => m.Id == id)).FirstOrDefault();
                    if (fresh == null) { _modelCache.Remove(id); }
                    else { RefreshCached(cached, fresh); }
                }
            }
        }

        // Puts another instance in the cache in place of the cached one with the same id. For RefreshCached, which runs under _sync.
        protected void Recache(TModel model)
        {
            _modelCache[model.Id] = model;
        }

        // Called with the live (cached) instance and a freshly loaded copy, under _sync. Default: evict.
        protected virtual void RefreshCached(TModel cached, TModel fresh)
        {
            _modelCache.Remove(cached.Id);
        }
    }
}
