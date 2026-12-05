using System;
using System.Threading.Tasks;
using Grpc.Core;
using MUD.Contracts;

namespace MUD.Core.Administration
{
    /// <summary>
    /// The Admin gRPC service served on frontends.sock (owner decisions D22, D66). A thin layer over <see cref="AdminApi"/>: it only maps
    /// a refused call to a gRPC status. A bad, revoked or unknown token answers Unauthenticated, a role that is too low answers
    /// PermissionDenied, and a game thread that did not run the call answers Unavailable. Messages are fixed sentences; no token, password or
    /// stored value is ever put in a status.
    /// </summary>
    public sealed class AdminService : Admin.AdminBase
    {
        private readonly AdminApi _api;

        public AdminService(AdminApi api)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
        }

        public override Task<WebAuthReply> WebAuthenticate(WebAuthRequest request, ServerCallContext context) { return Run(() => _api.WebAuthenticate(request)); }

        public override Task<Ack> Logout(TokenRequest request, ServerCallContext context) { return Run(() => _api.Logout(request)); }

        public override Task<SessionInfoReply> GetSession(TokenRequest request, ServerCallContext context) { return Run(() => _api.GetSession(request)); }

        public override Task<OwnPlayerReply> GetOwnPlayer(TokenRequest request, ServerCallContext context) { return Run(() => _api.GetOwnPlayer(request)); }

        public override Task<ChangePasswordReply> ChangePassword(ChangePasswordRequest request, ServerCallContext context) { return Run(() => _api.ChangePassword(request)); }

        public override Task<ListRoomsReply> ListRooms(TokenRequest request, ServerCallContext context) { return Run(() => _api.ListRooms(request)); }

        public override Task<GetRoomReply> GetRoom(GetRoomRequest request, ServerCallContext context) { return Run(() => _api.GetRoom(request)); }

        public override Task<RoomEditReply> CreateRoom(RoomEditRequest request, ServerCallContext context) { return Run(() => _api.CreateRoom(request)); }

        public override Task<RoomEditReply> UpdateRoom(RoomEditRequest request, ServerCallContext context) { return Run(() => _api.UpdateRoom(request)); }

        public override Task<RoomEditReply> DeleteRoom(DeleteRoomRequest request, ServerCallContext context) { return Run(() => _api.DeleteRoom(request)); }

        public override Task<RoomEditReply> MoveRoom(MoveRoomRequest request, ServerCallContext context) { return Run(() => _api.MoveRoom(request)); }

        public override Task<ListPlayersReply> ListPlayers(ListPlayersRequest request, ServerCallContext context) { return Run(() => _api.ListPlayers(request)); }

        public override Task<GetPlayerReply> GetPlayer(GetPlayerRequest request, ServerCallContext context) { return Run(() => _api.GetPlayer(request)); }

        public override Task<UpdatePlayerReply> UpdatePlayer(UpdatePlayerRequest request, ServerCallContext context) { return Run(() => _api.UpdatePlayer(request)); }

        public override Task<ListModulesReply> ListModules(TokenRequest request, ServerCallContext context) { return Run(() => _api.ListModules(request)); }

        public override Task<ModuleLogReply> GetModuleLog(ModuleLogRequest request, ServerCallContext context) { return Run(() => _api.GetModuleLog(request)); }

        public override Task<ListBehaviorsReply> ListBehaviors(TokenRequest request, ServerCallContext context) { return Run(() => _api.ListBehaviors(request)); }

        public override Task<ListCommandsReply> ListCommands(TokenRequest request, ServerCallContext context) { return Run(() => _api.ListCommands(request)); }

        public override Task<ModuleActionReply> StartModule(ModuleRequest request, ServerCallContext context) { return Run(() => _api.StartModule(request)); }

        public override Task<ModuleActionReply> StopModule(ModuleRequest request, ServerCallContext context) { return Run(() => _api.StopModule(request)); }

        public override Task<ModuleActionReply> RestartModule(ModuleRequest request, ServerCallContext context) { return Run(() => _api.RestartModule(request)); }

        public override Task<ModuleActionReply> StartModuleHandOver(ModuleRequest request, ServerCallContext context) { return Run(() => _api.StartModuleHandOver(request)); }

        public override Task<StartUpdateReply> StartModuleUpdate(ModuleRequest request, ServerCallContext context) { return Run(() => _api.StartModuleUpdate(request)); }

        public override Task<StartUpdateReply> StartModulesUpdateAll(TokenRequest request, ServerCallContext context) { return Run(() => _api.StartModulesUpdateAll(request)); }

        public override Task<UpdateStatusReply> GetUpdateStatus(TokenRequest request, ServerCallContext context) { return Run(() => _api.GetUpdateStatus(request)); }

        public override Task<StartUpdateReply> StartUpdate(StartUpdateRequest request, ServerCallContext context) { return Run(() => _api.StartUpdate(request)); }

        public override Task<AbortUpdateReply> AbortUpdate(TokenRequest request, ServerCallContext context) { return Run(() => _api.AbortUpdate(request)); }

        public override Task<SetUpdateBranchReply> SetUpdateBranch(SetUpdateBranchRequest request, ServerCallContext context) { return Run(() => _api.SetUpdateBranch(request)); }

        public override Task<DeploymentStatusReply> GetDeploymentStatus(TokenRequest request, ServerCallContext context) { return Run(() => _api.GetDeploymentStatus(request)); }

        public override Task<ClaudeUsageReply> GetClaudeUsage(GetClaudeUsageRequest request, ServerCallContext context) { return Run(() => _api.GetClaudeUsage(request)); }

        public override Task<ListFragmentsReply> ListFragments(ListLibraryRequest request, ServerCallContext context) { return Run(() => _api.ListFragments(request)); }

        public override Task<GetFragmentReply> GetFragment(LibraryIdRequest request, ServerCallContext context) { return Run(() => _api.GetFragment(request)); }

        public override Task<LibraryEditReply> CreateFragment(SaveFragmentRequest request, ServerCallContext context) { return Run(() => _api.CreateFragment(request)); }

        public override Task<LibraryEditReply> UpdateFragment(SaveFragmentRequest request, ServerCallContext context) { return Run(() => _api.UpdateFragment(request)); }

        public override Task<LibraryEditReply> DeleteFragment(LibraryIdRequest request, ServerCallContext context) { return Run(() => _api.DeleteFragment(request)); }

        public override Task<ListFeatureTemplatesReply> ListFeatureTemplates(ListLibraryRequest request, ServerCallContext context) { return Run(() => _api.ListFeatureTemplates(request)); }

        public override Task<GetFeatureTemplateReply> GetFeatureTemplate(LibraryIdRequest request, ServerCallContext context) { return Run(() => _api.GetFeatureTemplate(request)); }

        public override Task<LibraryEditReply> CreateFeatureTemplate(SaveFeatureTemplateRequest request, ServerCallContext context) { return Run(() => _api.CreateFeatureTemplate(request)); }

        public override Task<LibraryEditReply> UpdateFeatureTemplate(SaveFeatureTemplateRequest request, ServerCallContext context) { return Run(() => _api.UpdateFeatureTemplate(request)); }

        public override Task<LibraryEditReply> DeleteFeatureTemplate(LibraryIdRequest request, ServerCallContext context) { return Run(() => _api.DeleteFeatureTemplate(request)); }

        public override Task<ListNeighborPhrasesReply> ListNeighborPhrases(ListLibraryRequest request, ServerCallContext context) { return Run(() => _api.ListNeighborPhrases(request)); }

        public override Task<GetNeighborPhraseReply> GetNeighborPhrase(LibraryIdRequest request, ServerCallContext context) { return Run(() => _api.GetNeighborPhrase(request)); }

        public override Task<LibraryEditReply> CreateNeighborPhrase(SaveNeighborPhraseRequest request, ServerCallContext context) { return Run(() => _api.CreateNeighborPhrase(request)); }

        public override Task<LibraryEditReply> UpdateNeighborPhrase(SaveNeighborPhraseRequest request, ServerCallContext context) { return Run(() => _api.UpdateNeighborPhrase(request)); }

        public override Task<LibraryEditReply> DeleteNeighborPhrase(LibraryIdRequest request, ServerCallContext context) { return Run(() => _api.DeleteNeighborPhrase(request)); }

        public override Task<ListTerrainTypesReply> ListTerrainTypes(ListTerrainTypesRequest request, ServerCallContext context) { return Run(() => _api.ListTerrainTypes(request)); }

        public override Task<GetTerrainTypeReply> GetTerrainType(TerrainTypeIdRequest request, ServerCallContext context) { return Run(() => _api.GetTerrainType(request)); }

        public override Task<TerrainTypeEditReply> CreateTerrainType(SaveTerrainTypeRequest request, ServerCallContext context) { return Run(() => _api.CreateTerrainType(request)); }

        public override Task<TerrainTypeEditReply> UpdateTerrainType(SaveTerrainTypeRequest request, ServerCallContext context) { return Run(() => _api.UpdateTerrainType(request)); }

        public override Task<TerrainTypeEditReply> DeleteTerrainType(TerrainTypeIdRequest request, ServerCallContext context) { return Run(() => _api.DeleteTerrainType(request)); }

        public override Task<ListAreasReply> ListAreas(TokenRequest request, ServerCallContext context) { return Run(() => _api.ListAreas(request)); }

        public override Task<GetAreaReply> GetArea(AreaIdRequest request, ServerCallContext context) { return Run(() => _api.GetArea(request)); }

        public override Task<AreaEditReply> CreateArea(SaveAreaRequest request, ServerCallContext context) { return Run(() => _api.CreateArea(request)); }

        public override Task<AreaEditReply> UpdateArea(SaveAreaRequest request, ServerCallContext context) { return Run(() => _api.UpdateArea(request)); }

        public override Task<AreaEditReply> DeleteArea(AreaIdRequest request, ServerCallContext context) { return Run(() => _api.DeleteArea(request)); }

        public override Task<ListItemTemplatesReply> ListItemTemplates(ListItemTemplatesRequest request, ServerCallContext context) { return Run(() => _api.ListItemTemplates(request)); }

        public override Task<GetItemTemplateReply> GetItemTemplate(ItemTemplateIdRequest request, ServerCallContext context) { return Run(() => _api.GetItemTemplate(request)); }

        public override Task<ItemTemplateEditReply> CreateItemTemplate(SaveItemTemplateRequest request, ServerCallContext context) { return Run(() => _api.CreateItemTemplate(request)); }

        public override Task<ItemTemplateEditReply> UpdateItemTemplate(SaveItemTemplateRequest request, ServerCallContext context) { return Run(() => _api.UpdateItemTemplate(request)); }

        public override Task<ItemTemplateEditReply> DeleteItemTemplate(ItemTemplateIdRequest request, ServerCallContext context) { return Run(() => _api.DeleteItemTemplate(request)); }

        public override Task<ListItemTemplateReferencesReply> ListItemTemplateReferences(ItemTemplateIdRequest request, ServerCallContext context) { return Run(() => _api.ListItemTemplateReferences(request)); }

        public override Task<ListNpcTemplatesReply> ListNpcTemplates(ListNpcTemplatesRequest request, ServerCallContext context) { return Run(() => _api.ListNpcTemplates(request)); }

        public override Task<GetNpcTemplateReply> GetNpcTemplate(NpcTemplateIdRequest request, ServerCallContext context) { return Run(() => _api.GetNpcTemplate(request)); }

        public override Task<NpcTemplateEditReply> CreateNpcTemplate(SaveNpcTemplateRequest request, ServerCallContext context) { return Run(() => _api.CreateNpcTemplate(request)); }

        public override Task<NpcTemplateEditReply> UpdateNpcTemplate(SaveNpcTemplateRequest request, ServerCallContext context) { return Run(() => _api.UpdateNpcTemplate(request)); }

        public override Task<NpcTemplateEditReply> DeleteNpcTemplate(NpcTemplateIdRequest request, ServerCallContext context) { return Run(() => _api.DeleteNpcTemplate(request)); }

        public override Task<GenerationReply> RegenerateMap(RegenerateMapRequest request, ServerCallContext context) { return Run(() => _api.RegenerateMap(request)); }

        public override Task<GenerationReply> RegenerateRooms(RegenerateRoomsRequest request, ServerCallContext context) { return Run(() => _api.RegenerateRooms(request)); }

        public override Task<GenerationReply> UpdateRooms(UpdateRoomsRequest request, ServerCallContext context) { return Run(() => _api.UpdateRooms(request)); }

        public override Task<TerrainColorsReply> ListTerrainColors(TokenRequest request, ServerCallContext context) { return Run(() => _api.ListTerrainColors(request)); }

        public override Task<ListSeedMapsReply> ListSeedMaps(ListSeedMapsRequest request, ServerCallContext context) { return Run(() => _api.ListSeedMaps(request)); }

        public override Task<GetSeedMapReply> GetSeedMap(SeedMapNameRequest request, ServerCallContext context) { return Run(() => _api.GetSeedMap(request)); }

        public override Task<SeedMapEditReply> CreateSeedMap(SaveSeedMapRequest request, ServerCallContext context) { return Run(() => _api.CreateSeedMap(request)); }

        public override Task<SeedMapEditReply> UpdateSeedMap(SaveSeedMapRequest request, ServerCallContext context) { return Run(() => _api.UpdateSeedMap(request)); }

        public override Task<SeedMapEditReply> DeleteSeedMap(SeedMapNameRequest request, ServerCallContext context) { return Run(() => _api.DeleteSeedMap(request)); }

        public override Task<ValidateSeedMapReply> ValidateSeedMap(ValidateSeedMapRequest request, ServerCallContext context) { return Run(() => _api.ValidateSeedMap(request)); }

        public override Task<ListWoundTypesReply> ListWoundTypes(TokenRequest request, ServerCallContext context) { return Run(() => _api.ListWoundTypes(request)); }

        public override Task<GetWoundTypeReply> GetWoundType(WoundTypeIdRequest request, ServerCallContext context) { return Run(() => _api.GetWoundType(request)); }

        public override Task<WoundTypeEditReply> CreateWoundType(SaveWoundTypeRequest request, ServerCallContext context) { return Run(() => _api.CreateWoundType(request)); }

        public override Task<WoundTypeEditReply> UpdateWoundType(SaveWoundTypeRequest request, ServerCallContext context) { return Run(() => _api.UpdateWoundType(request)); }

        public override Task<WoundTypeEditReply> DeleteWoundType(WoundTypeIdRequest request, ServerCallContext context) { return Run(() => _api.DeleteWoundType(request)); }

        public override Task<ExportAreaReply> ExportArea(ExportAreaRequest request, ServerCallContext context) { return Run(() => _api.ExportArea(request)); }

        public override Task<ListAuditReply> ListAudit(ListAuditRequest request, ServerCallContext context) { return Run(() => _api.ListAudit(request)); }

        // The database calls block, so they run on a pool thread and never hold a Kestrel request thread.
        private static Task<T> Run<T>(Func<T> call)
        {
            return Task.Run(() =>
            {
                try { return call(); }
                catch (AdminCallException ex) { throw new RpcException(new Status(ToStatus(ex.Failure), ex.Message)); }
            });
        }

        public static StatusCode ToStatus(AdminFailure failure)
        {
            switch (failure)
            {
                case AdminFailure.Unauthenticated: return StatusCode.Unauthenticated;
                case AdminFailure.Forbidden: return StatusCode.PermissionDenied;
                default: return StatusCode.Unavailable;
            }
        }
    }
}
