using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DotAgeCoop.Net;
using DotAgeCoop.Sync;
using UnityEngine;
using static DotAgeCoop.Net.CoopMessageType;

public class ResourcesContainer
{
    public int currentValue, addedValue;
    public void ForceCurrentValue(int value) => currentValue = value;
}
public class ResourceType
{
    public int ID;
    public ResourcesContainer pool = new();
    public ResourceType Juxtaposing() => this;
}
public class ScalesHandler
{
    public static Dictionary<int, float> GetTotGemValue_cache = new();
    public ResourceType up = new() { ID = 10 }, down = new() { ID = 11 };
    public ResourceType GetGemForLowering() => down;
    public ResourceType GetGemForRising() => up;
    public ScalesHandler[] GameplayScales => new[] { this };
    public int refreshes;
    public void RefreshThreatValues(bool gemsToo, bool forced) { if (forced && gemsToo) refreshes++; }
}
public class Worker
{
    public Building WorkingBuilding;
    public WorkAction workAction = WorkAction.Use;
}
public partial class Building
{
    public Building saveData => this;
    public Building feedback => this;
    public Building assignedPipoPopUp => this;
    public int Cap, current, refreshes;
    public int CurrentHitpoints = 4;
    public bool ruined;
    public void ForceBuildingStage(int stage) => CurrentBuildingStage = stage;
    public void SetState(BuildingState state)
    {
        ruined = state == BuildingState.Ruins;
        IsBuilt = state == BuildingState.Built;
        if (ruined) CurrentHitpoints = 0;
    }
    public int[] uids = Array.Empty<int>();
    public int NWorkers => uids.Length;
    public void RefreshInResourcePopUps() => refreshes++;
    public void RefreshOutResourcePopUps() => refreshes++;
}
public partial class Game
{
    public Game pipsHandler => this;
    public Game resourcesHandler => this;
    public Game PredictionBattleHandler => this;
    public bool IsCurrentlyBattling;
    public ScalesHandler scalesHandler = new();
    public ScalesHandler scalesHandlerGUI => scalesHandler;
    public ResourcesContainer GetResourceContainer(ResourceType type) => type.pool;
    public Worker pip = new();
    public Worker GetPipByUID(int id) => id == 7 ? pip : null;
    public List<MapTerrain> tiles = new();
    public List<MapTerrain> GetAllInnerTerrains() => tiles;
    public Building Site(int x, int cap, params int[] workers)
    {
        var t = new MapTerrain { cell = (x, 2) };
        t.Building = new Building { terrain = t, IsBuilt = true, Cap = cap, uids = workers };
        t.Building.definition.IsSelfDepleting = true;
        t.Building.definition.IsCropField = t.Building.definition.AutoRuinsOnDepletion = true;
        t.Building.definition.ID = 5;
        tiles.Add(t);
        return t.Building;
    }
}

namespace DotAgeCoop.Sync
{
    // Exercise real capture, transport, decode, gates and reconciliation.
    // Only the call into the engine's worker/action system is simulated.
    public sealed partial class PipOrderSyncService
    {
        private readonly CoopSession _session;
        private readonly MelonLoader.MelonLogger.Instance _log = new();
        private readonly List<Building> _pendingWorkBuildings = new();
        private Building _pendingWorkBuilding = null;
        private bool _applyingRemote, _hasPendingRetry = false;
        private bool ShouldSuppressPipWorkMotion() => false;
        private static FieldInfo AssignedPipoCurrentField = typeof(Building).GetField("current");
        public List<int> repairs = new();
        public PipOrderSyncService(CoopSession session)
        {
            _session = session;
            session.MessageReceived += (_, type, data) => { if (type == DaytimeSnapshot) ApplyDaytime(data); };
        }
        public void Poll() => TickDaytime();
        public void Click() => SendWorkIntent(default);
        private static bool TryCaptureBuildingWorkState(Building b, out PipOrderPayload data)
        {
            data = new PipOrderPayload {
                TerrainI = b.terrain.cell.i, TerrainJ = b.terrain.cell.j, BuildingDefId = b.definition.ID,
                WorkAction = (int)WorkAction.Use, WorkerUids = b.uids,
                Flags = PipOrderFlags.WorkerRoster | (b.NWorkers > 0 ? PipOrderFlags.BuildingActivated : 0)
            };
            return true;
        }
        private static bool TryResolveBuilding(PipOrderPayload order, out Building b)
        {
            b = Game.I.tiles.FirstOrDefault(t => t.cell == (order.TerrainI, order.TerrainJ))?.Building;
            return b != null;
        }
        private static bool RosterUidsMatch(Building b, int[] uids) => b.uids.SequenceEqual(uids);
        private static void RefreshBuildingProductionLists(Building b) {}
        private static bool ApplyActionTarget(Building b, PipOrderPayload order) => true;
        private static void SyncAssignedWorkerIcons(Building b) => b.current = b.NWorkers;
        private void SyncWorkerRoster(Building b, WorkAction action, int param, int[] uids, bool active, int exchange = -1)
        {
            repairs.Add(b.terrain.cell.i);
            b.uids = uids;
            Game.I.pip.WorkingBuilding = active ? b : null;
            SyncAssignedWorkerIcons(b);
        }
    }
}

partial class Program
{
    static void DaytimeChecks()
    {
        var host = new Program(true);
        Game.Ready = true;
        Game.I.mapController = Game.I;
        Game.I.Site(1, 3, 7);
        Game.I.Site(2, 0);
        Game.I.Site(3, 5);
        Game.I.Site(4, 0).SetState(BuildingState.Ruins);
        Game.I.Site(5, 4).CurrentBuildingStage = 2;
        Game.I.Site(6, 4);
        Game.I.scalesHandler.up.pool.currentValue = 2;
        Game.I.scalesHandler.up.pool.addedValue = 1;
        var sender = new PipOrderSyncService(host.session);
        sender.Poll();
        sender.Poll();
        Check(host.Sent(DaytimeSnapshot) == 1, "daytime checks are rate limited");
        var packet = host.steam.Sent.Last().Data;
        bool Decode(byte[] data) => DaytimeState.TryRead(data, Game.CurrentDay, Game.CurrentTurn, out _);
        Check(Decode(packet) && Enumerable.Range(0, packet.Length).All(n => !Decode(packet[..n])),
            "only complete daytime snapshots decode");
        Check(!DaytimeState.TryRead(packet, Game.CurrentDay - 1, Game.CurrentTurn, out _) &&
              !DaytimeState.TryRead(packet, Game.CurrentDay, Game.CurrentTurn + 1, out _), "stale day or turn rejected");
        DaytimeState.TryRead(packet, Game.CurrentDay, Game.CurrentTurn, out var state);
        var duplicate = state.Sites[0];
        duplicate.Order.TerrainI = 4;
        state.Sites.Add(duplicate);
        Check(!Decode(state.Pack()), "same worker at two sites rejected");

        var guest = new Program(false);
        Game.Ready = true;
        Game.I.mapController = Game.I;
        var client = new PipOrderSyncService(guest.session);
        var field = Game.I.Site(1, 0);
        var old = Game.I.Site(2, 2, 7);
        Game.I.pip.WorkingBuilding = old;
        var changed = Game.I.Site(3, 8);
        changed.definition.ID++;
        var depleted = Game.I.Site(4, 2);
        var refilled = Game.I.Site(5, 0);
        refilled.SetState(BuildingState.Ruins);
        var damaged = Game.I.Site(6, 2);
        damaged.SetState(BuildingState.Ruins);
        var scales = Game.I.scalesHandler;
        scales.down.pool.currentValue = 9;
        void ReceiveState() => guest.Receive(DaytimeSnapshot, packet);
        guest.steam.Members.Add(3);
        guest.Receive(DaytimeSnapshot, packet, 3);
        Check(field.Cap == 0 && scales.refreshes == 0, "non-host cannot change daytime state");
        Game.I.IsCurrentlyBattling = true;
        ReceiveState();
        Game.I.IsCurrentlyBattling = false;
        CoopWorldGate.Active = true;
        ReceiveState();
        CoopWorldGate.Active = false;
        Check(scales.refreshes == 0, "battle and turn gates defer to normal sync");
        client.Click();
        ReceiveState();
        Check(field.Cap == 0, "do not overwrite an in-flight worker click");
        Time.unscaledTime += 2;
        ReceiveState();
        Check(field.Cap == 3 && old.Cap == 0 && field.refreshes == 2 && old.refreshes == 2,
            "remaining harvests and depleted fields agree");
        Check(changed.Cap == 8, "skip replacement building at same coordinates");
        Check(depleted.ruined && depleted.Cap == 0, "exhausted crop becomes depleted without a harvest");
        Check(refilled.IsBuilt && refilled.Cap == 4 && refilled.CurrentBuildingStage == 2 &&
              refilled.CurrentHitpoints == 4, "restore field after host refill");
        Check(damaged.ruined, "a damaged field with remaining crops stays ruined");
        Check(client.repairs.SequenceEqual(new[] { 2, 1 }) && Game.I.pip.WorkingBuilding == field,
            "release old worker assignment before moving it");
        Check(scales.up.pool.currentValue == 2 && scales.up.pool.addedValue == 1 &&
              scales.down.pool.currentValue == 0 && scales.refreshes == 1, "clear spent gems and refresh chance UI");
        field.current = 0;
        ReceiveState();
        Check(field.current == 1 && client.repairs.Count == 2 && field.refreshes == 2,
            "repair stale icon without replaying work or harvest");
        Game.I.pip.WorkingBuilding = null;
        ReceiveState();
        Check(Game.I.pip.WorkingBuilding == field, "repair worker missing its workplace even with matching roster");
    }
}
