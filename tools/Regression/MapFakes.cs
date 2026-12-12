using System;
using DotAgeCoop.Net;
using MelonLoader;
using Steamworks;

public enum WorkAction { Upgrade, Task, NONE, Use }
public enum BuildingState { Planning, Ruins, Built }
public class BuildingDefinition { public bool IsSelfDepleting, IsCropField, AutoRuinsOnDepletion; public int ID; }
public partial class Building
{
    public MapTerrain terrain;
    public BuildingDefinition definition = new(), actionBuildingDef;
    public bool isInstantBonus, IsBuilt, IsWip, Planning;
    public int CurrentBuildingStage;
    public bool IsState(BuildingState state) => state == BuildingState.Planning ? Planning : state == BuildingState.Ruins && ruined;
    public bool Success;
    public Building ActionLogicFor(WorkAction action) => this;
    public void SetTargets(MapTerrain t, Building b, object target, Building self) {}
    public bool TryPerform(bool side) => Success;
}

public class MapTerrain
{
    public (int i, int j) cell;
    public Building Building;
    public bool HasBuilding() => Building != null;
    public bool HasHiddenBuilding;
    public void ClearBuilding(bool forceClear) { Building = null; HasHiddenBuilding = false; }
}
public class BuildingPlacementHandler
{
    public MapTerrain planningTerrain;
    public void HideAndDeselect(bool ignoreTutorial) => planningTerrain = null;
}

namespace DotAgeCoop.Sync
{
    public static class CoopWorldGate { public static bool Active; }

    // Keep the network, cadence, capture and cleanup code under test. Stand in
    // for the larger world service's dependency on the Unity map and economy.
    public sealed partial class GameSyncService
    {
        private readonly CoopSession _session;
        private readonly MelonLogger.Instance _log = new();
        private bool _applyingTerrain = false, _applyingRemote = false;
        private static int[] CaptureBuilderUids(Building b) => Array.Empty<int>();
        private bool ShouldBroadcastDaytimeTerrainTile() => true;
        private TerrainTilePayload[] CaptureAllTerrainTiles() => Array.Empty<TerrainTilePayload>();
        private BuildingPlacementPayload[] CaptureAllBuildingsForSnapshot() => Buildings;
        private void SendResourcesAndFoodTo(CSteamID peer) {}
        private bool TryCaptureTerrainTile(MapTerrain terrain, out TerrainTilePayload data)
        {
            data = new TerrainTilePayload { TerrainI = terrain.cell.i, TerrainJ = terrain.cell.j };
            return true;
        }
        public BuildingPlacementPayload[] Buildings = Array.Empty<BuildingPlacementPayload>();
        public GameSyncService(CoopSession session) { _session = session; _placementNotice = ""; _noticeUntil = 0; }
        public void Tick() => TickMapRepair();
        public void Compare(byte[] data) => CompareBuildings(data);
        public void Repair(ulong peer) => SendMapRepair(new CSteamID(peer));
        public void Reject(ulong peer, MapTerrain tile) => RejectPlacement(new CSteamID(peer),
            new BuildingPlacementPayload { TerrainI = tile.cell.i, TerrainJ = tile.cell.j }, "Tile occupied", tile);
        public static void Remove(MapTerrain tile) => ClearMirroredCell(tile);
        public static bool Upgrade(Building b, BuildingDefinition def) => TryStartBuildingAction(b, def, WorkAction.Upgrade);
    }
}
