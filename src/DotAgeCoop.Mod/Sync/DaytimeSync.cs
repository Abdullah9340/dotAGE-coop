using System;
using System.Collections.Generic;
using DotAgeCoop.Net;
using UnityEngine;

namespace DotAgeCoop.Sync
{
    public sealed partial class PipOrderSyncService
    {
        private float _nextDaytimeCheck;
        private float _ignoreDaytimeUntil;

        private void SendWorkIntent(PipOrderPayload intent)
        {
            // Let the normal ordered response win over a checkpoint in flight.
            _ignoreDaytimeUntil = Time.unscaledTime + 1.5f;
            _session.SendToHost(CoopMessageType.PipOrderIntent, CoopProtocol.PackPipOrder(intent));
        }

        private bool DaytimeReady()
        {
            var game = Game.I;
            return _session.Active && _session.HasCoopPartner && !_applyingRemote &&
                   !_hasPendingRetry && _pendingWorkBuildings.Count == 0 && _pendingWorkBuilding == null &&
                   Game.Ready && game != null && game.GameIsStarted() && game.mapController != null &&
                   game.pipsHandler != null && game.resourcesHandler != null && game.scalesHandler != null &&
                   !game.IsCurrentlyLoading && !game.IsGeneratingGame && !game.isPerformingFirstPlacement &&
                   game.IsPlayTime() && !game.IsAnyPassTurnTime() && !ShouldSuppressPipWorkMotion() &&
                   !CoopWorldGate.Active && !GameBootstrapService.ClientShouldIgnoreRemoteGameplaySync() &&
                   (game.PredictionBattleHandler == null || !game.PredictionBattleHandler.IsCurrentlyBattling);
        }

        private static Dictionary<int, ResourcesContainer> GemPools()
        {
            var pools = new Dictionary<int, ResourcesContainer>();
            var rh = Game.I.resourcesHandler;
            void Include(ResourceType type)
            {
                if (type == null) return;
                type = type.Juxtaposing();
                if (type == null || pools.ContainsKey(type.ID)) return;
                var pool = rh.GetResourceContainer(type);
                if (pool != null) pools.Add(type.ID, pool);
            }
            foreach (var scale in Game.I.scalesHandler.GameplayScales)
            {
                if (scale == null) continue;
                Include(scale.GetGemForLowering());
                Include(scale.GetGemForRising());
            }
            return pools;
        }

        private void TickDaytime()
        {
            if (!_session.IsHost || !_session.Active || Time.unscaledTime < _nextDaytimeCheck)
                return;
            _nextDaytimeCheck = Time.unscaledTime + 1f;
            try
            {
                if (!DaytimeReady()) return;
                _nextDaytimeCheck = Time.unscaledTime + 6f;
                var state = new DaytimeState { Day = Game.CurrentDay, Turn = Game.CurrentTurn };
                foreach (var pair in GemPools())
                {
                    var pool = pair.Value;
                    if (pool.currentValue >= 0)
                        state.Gems.Add(new DaytimeState.Gem {
                            Id = pair.Key, Current = pool.currentValue, Added = pool.addedValue
                        });
                }
                foreach (var terrain in Game.I.mapController.GetAllInnerTerrains())
                {
                    var b = terrain?.Building;
                    if (b == null || b.definition == null || b.terrain != terrain ||
                        b.IsState(BuildingState.Planning) ||
                        !TryCaptureBuildingWorkState(b, out var order) || order.WorkerUids.Length != b.NWorkers)
                        continue;
                    bool exhausted = IsExhaustedField(b);
                    if (b.IsState(BuildingState.Ruins) && !exhausted) continue;
                    state.Sites.Add(new DaytimeState.Site {
                        Order = order, Built = b.IsBuilt,
                        Cap = (b.IsBuilt && b.definition.IsSelfDepleting) || exhausted ? b.saveData.Cap : -1,
                        Hitpoints = b.CurrentHitpoints, Stage = b.CurrentBuildingStage
                    });
                }
                _session.Broadcast(CoopMessageType.DaytimeSnapshot, state.Pack());
            }
            catch (Exception ex) { _log.Warning("[Daytime] Capture: " + ex.Message); }
        }

        private void ApplyDaytime(byte[] bytes)
        {
            if (_session.IsHost || Time.unscaledTime < _ignoreDaytimeUntil || !DaytimeReady() ||
                !DaytimeState.TryRead(bytes, Game.CurrentDay, Game.CurrentTurn, out var state))
                return;

            _applyingRemote = true;
            try
            {
                int caps = 0, rosters = 0, gems = 0;
                // Empty old workplaces first. Reassignments between two occupied
                // sites also go through EnsureWorkerTravelsAndWorks.
                for (int pass = 0; pass < 2; pass++)
                foreach (var site in state.Sites)
                {
                    var order = site.Order;
                    bool empty = order.WorkerUids.Length == 0;
                    if (empty != (pass == 0) || !TryResolveBuilding(order, out var b) ||
                        b.definition == null || b.definition.ID != order.BuildingDefId || b.IsState(BuildingState.Planning))
                        continue;
                    bool transitioned = RepairFieldState(b, site);
                    if (transitioned) caps++;
                    if (b.IsBuilt != site.Built || b.IsState(BuildingState.Ruins)) continue;
                    if (site.Cap >= 0 && b.IsBuilt && b.definition.IsSelfDepleting &&
                        (transitioned || b.saveData.Cap != site.Cap))
                    {
                        // Don't run the game's harvest/refill event or grant output twice.
                        b.saveData.Cap = site.Cap;
                        if (!transitioned) caps++;
                        b.feedback?.RefreshInResourcePopUps();
                        b.feedback?.RefreshOutResourcePopUps();
                        RefreshBuildingProductionLists(b);
                    }
                    if (RepairWorkers(b, order)) rosters++;
                }

                // Zero is significant after an event. Restrict writes to actual
                // scale resources and leave food and spending reservations alone.
                var pools = GemPools();
                foreach (var gem in state.Gems)
                {
                    if (!pools.TryGetValue(gem.Id, out var pool) ||
                        (pool.currentValue == gem.Current && pool.addedValue == gem.Added))
                        continue;
                    pool.ForceCurrentValue(gem.Current);
                    pool.addedValue = gem.Added;
                    gems++;
                }
                ScalesHandler.GetTotGemValue_cache.Clear();
                Game.I.scalesHandlerGUI?.RefreshThreatValues(gemsToo: true, forced: true);
                if (rosters + caps + gems > 0)
                    _log.Msg($"[Daytime] Repaired rosters={rosters} harvests={caps} gems={gems}");
            }
            catch (Exception ex) { _log.Warning("[Daytime] Apply: " + ex.Message); }
            finally { _applyingRemote = false; }
        }

        private static bool IsExhaustedField(Building b) =>
            b.definition.IsCropField && b.definition.AutoRuinsOnDepletion && b.definition.IsSelfDepleting &&
            b.IsState(BuildingState.Ruins) && b.saveData.Cap == 0 && b.NWorkers == 0;

        private bool RepairFieldState(Building b, DaytimeState.Site site)
        {
            // Only depletion ruins are eligible. Never rebuild damaged buildings
            // or replace construction and upgrade previews.
            if (!b.definition.IsCropField || !b.definition.AutoRuinsOnDepletion || !b.definition.IsSelfDepleting ||
                b.IsWip || site.Cap < 0 || b.IsBuilt == site.Built)
                return false;
            if (site.Built && site.Cap > 0 && site.Hitpoints > 0 && site.Stage >= 0 && IsExhaustedField(b))
            {
                b.SetState(BuildingState.Built);
                b.CurrentHitpoints = site.Hitpoints;
                b.ForceBuildingStage(site.Stage);
                return true;
            }
            if (!site.Built && site.Cap == 0 && site.Hitpoints == 0 && b.IsBuilt && site.Order.WorkerUids.Length == 0)
            {
                if (b.NWorkers > 0) SyncWorkerRoster(b, WorkAction.Use, 0, Array.Empty<int>(), false);
                b.saveData.Cap = 0;
                b.ForceBuildingStage(0);
                b.SetState(BuildingState.Ruins);
                return true;
            }
            return false;
        }

        private bool RepairWorkers(Building b, PipOrderPayload order)
        {
            var uids = order.WorkerUids;
            bool matches = RosterUidsMatch(b, uids);
            foreach (int uid in uids)
            {
                var worker = Game.I.pipsHandler.GetPipByUID(uid);
                if (worker == null) return false;
                if (worker.WorkingBuilding != b || worker.workAction == WorkAction.NONE)
                    matches = false;
            }
            if (matches)
            {
                var popup = b.feedback?.assignedPipoPopUp;
                if (popup != null && AssignedPipoCurrentField?.GetValue(popup) is int count && count != uids.Length)
                    SyncAssignedWorkerIcons(b);
                return false;
            }
            if (!ApplyActionTarget(b, order)) return false;
            var action = uids.Length == 0 ? WorkAction.Use : (WorkAction)order.WorkAction;
            bool active = (order.Flags & PipOrderFlags.BuildingActivated) != 0;
            SyncWorkerRoster(b, action, order.Param, uids, active, order.ExchangeId);
            return true;
        }
    }
}
