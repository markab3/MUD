using System.Collections.Generic;
using MongoDB.Bson;
using MUD.Core.Repositories.Interfaces;

namespace MUD.Core.Import
{
    // Adapts IRoomRepository to the importer's store. Only field-level operations are exposed.
    public class RoomRepositoryImportStore : IRoomImportStore
    {
        private readonly IRoomRepository _repository;

        public RoomRepositoryImportStore(IRoomRepository repository)
        {
            _repository = repository;
        }

        public BsonDocument Find(string id)
        {
            return _repository.GetRawDocument(id);
        }

        public List<string> FindIdsByArea(string area)
        {
            return _repository.GetIdsByField("Area", area);
        }

        public void Upsert(string id, BsonDocument set, BsonDocument setOnInsert)
        {
            _repository.UpsertFields(id, set, setOnInsert);
        }

        public void Replace(string id, BsonDocument document)
        {
            ((MUD.Data.ISnapshotRepository)_repository).ReplaceDocument(id, document);
            // Setting a field to the value it has makes the live room (if there is one) take the new kind.
            _repository.UpsertFields(id, new BsonDocument("Area", document.GetValue("Area", BsonNull.Value)), null);
        }
    }
}
