using System;
using DotAgeCoop.Net;
using Steamworks;
using UnityEngine;

namespace DotAgeCoop.Sync
{
    public sealed partial class GameSyncService
    {
        private const string MapRequest = "repair-buildings";
        private readonly MapRepair _mapRepair = new MapRepair();
        private float _nextMapCheck;
        private string _placementNotice;
        private float _noticeUntil;

        private bool CanCompareMap()
        {
            return _session.Active && _session.HasCoopPartner && Game.Ready && Game.I != null &&
                   Game.I.GameIsStarted() && !Game.I.IsCurrentlyLoading && !Game.I.IsGeneratingGame &&
                   Game.I.IsPlayTime() && !GameBootstrapService.ClientShouldIgnoreRemoteGameplaySync() &&
                   !_applyingRemote && !_applyingTerrain && !CoopWorldGate.Active;
        }

        private void TickMapRepair()
        {
            if (!_session.Active || !_session.HasCoopPartner)
                return;

            float now = Time.unscaledTime;
            if (now < _nextMapCheck)
                return;
            _nextMapCheck = now + 1f;
            if (!_session.IsHost)
            {
                if (_mapRepair.TakeRequest(now, CanCompareMap()))
                    _session.SendToHost(CoopMessageType.WorldStateRequest, CoopProtocol.StringPayload(MapRequest));
                return;
            }

            if (!CanCompareMap() || Game.I.isPerformingFirstPlacement)
                return;
            _nextMapCheck = now + 6f;
            int fingerprint = MapFingerprint();
            _session.Broadcast(CoopMessageType.BuildingFingerprint, BitConverter.GetBytes(fingerprint));
        }

        private int MapFingerprint()
        {
            return BuildingSyncRules.Fingerprint(CaptureAllBuildingsForSnapshot()) ^
                   BuildingSyncRules.TerrainFingerprint(CaptureAllTerrainTiles());
        }

        private void CompareBuildings(byte[] payload)
        {
            if (payload == null || payload.Length != 4 || !CanCompareMap())
                return;
            int host = BitConverter.ToInt32(payload, 0);
            try { _mapRepair.Observe(host, MapFingerprint()); }
            catch (Exception ex) { _log.Warning("[World] Compare map: " + ex.Message); }
        }

        private void SendMapRepair(CSteamID peer)
        {
            if (!CanCompareMap() || Game.I.isPerformingFirstPlacement)
                return;

            var buildings = CaptureAllBuildingsForSnapshot();
            if (buildings.Length == 0)
                return;
            var terrain = new TerrainSnapshotPayload { Tiles = CaptureAllTerrainTiles() };
            var world = new WorldBuildingsSnapshotPayload { Buildings = buildings };
            _session.SendTo(peer, CoopMessageType.TerrainSnapshot, CoopProtocol.PackTerrainSnapshot(terrain));
            _session.SendTo(peer, CoopMessageType.WorldBuildingsSnapshot, CoopProtocol.PackWorldBuildingsSnapshot(world));
            SendResourcesAndFoodTo(peer);
            _log.Msg("[World] Sent map repair (" + buildings.Length + " buildings)");
        }

        private void RejectPlacement(CSteamID peer, BuildingPlacementPayload data, string reason,
            MapTerrain terrain = null)
        {
            string tile = data.TerrainI + ", " + data.TerrainJ;
            _log.Msg("[World] Rejected placement at " + tile + " def=" + data.BuildingDefId + " " + reason);
            _session.SendTo(peer, CoopMessageType.BuildingPlaceRejected,
                CoopProtocol.StringPayload(reason + " (" + tile + ")"));

            if (terrain == null || !ShouldBroadcastDaytimeTerrainTile())
                return;

            // Repair the requested tile immediately, including a stale empty cell.
            if (TryCaptureTerrainTile(terrain, out var current))
                _session.SendTo(peer, CoopMessageType.TerrainChanged, CoopProtocol.PackTerrainTile(current));
            if (!terrain.HasBuilding())
            {
                var removed = new BuildingRemovedPayload { TerrainI = data.TerrainI, TerrainJ = data.TerrainJ };
                _session.SendTo(peer, CoopMessageType.BuildingRemoved, CoopProtocol.PackBuildingRemoved(removed));
            }
            else if (terrain.Building != null && !terrain.Building.IsState(BuildingState.Planning))
            {
                _session.SendTo(peer, CoopMessageType.BuildingPlaced,
                    CoopProtocol.PackBuildingPlacement(CapturePlacement(terrain.Building, false)));
            }
        }

        public void DrawPlacementNotice()
        {
            if (string.IsNullOrEmpty(_placementNotice) || Time.unscaledTime >= _noticeUntil)
                return;
            float width = Math.Min(520f, Screen.width - 20f);
            var style = new GUIStyle(GUI.skin.box)
            {
                alignment = TextAnchor.MiddleCenter, fontSize = 16, richText = false, wordWrap = true
            };
            GUI.Box(new Rect((Screen.width - width) / 2f, Screen.height * 0.73f, width, 48f),
                _placementNotice, style);
        }

        private static BuildingPlacementPayload CapturePlacement(Building b, bool first)
        {
            bool instant = first || b.isInstantBonus || b.IsBuilt || b.IsState(BuildingState.Ruins);
            return new BuildingPlacementPayload
            {
                TerrainI = b.terrain.cell.i,
                TerrainJ = b.terrain.cell.j,
                BuildingDefId = b.definition.ID,
                BuildingStage = b.CurrentBuildingStage,
                Flags = instant ? CoopProtocol.BuildingFlagInstant :
                    (b.IsWip ? CoopProtocol.BuildingFlagWip : 0),
                BuilderUids = instant ? Array.Empty<int>() : CaptureBuilderUids(b)
            };
        }

        // FinalDestroy alone leaves MapTerrain.currentBuilding pointing at a dead
        // object. Always clear through the tile so HasBuilding and pathing agree.
        private static void ClearMirroredCell(MapTerrain terrain)
        {
            var handler = Game.I.BuildingPlacementHandler;
            if (handler != null && handler.planningTerrain == terrain)
                handler.HideAndDeselect(ignoreTutorial: true);
            if (terrain.HasBuilding() || terrain.HasHiddenBuilding)
                terrain.ClearBuilding(forceClear: true);
        }

        private static bool TryStartBuildingAction(Building building, BuildingDefinition def, WorkAction action)
        {
            var previous = building.actionBuildingDef;
            bool started = false;
            try
            {
                building.actionBuildingDef = def;
                var logic = building.ActionLogicFor(action);
                if (logic == null)
                    return false;
                logic.SetTargets(building.terrain, building, null, building);
                started = logic.TryPerform(false);
                return started;
            }
            finally
            {
                if (!started)
                    building.actionBuildingDef = previous;
            }
        }
    }
}
