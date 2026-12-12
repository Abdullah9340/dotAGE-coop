using System;
using System.Collections.Generic;
using DotAgeCoop.Net;

namespace DotAgeCoop.Sync
{
    internal static class BuildingSyncRules
    {
        // Moving a placement preview calls FinalDestroy, as does disposing the
        // hidden predecessor of an upgrade. Neither removes the visible building.
        public static bool IsRemoval(bool resetting, bool hidden, bool planning)
        {
            return !resetting && !hidden && !planning;
        }

        public static long Cell(int i, int j) => ((long)i << 32) | (uint)j;

        // Sort by cell so player-specific enumeration order and builder selection
        // do not produce a repair on every check. The hash is only a change hint.
        public static int Fingerprint(BuildingPlacementPayload[] buildings)
        {
            var entries = new SortedDictionary<long, BuildingPlacementPayload>();
            foreach (var b in buildings)
                entries[Cell(b.TerrainI, b.TerrainJ)] = b;
            unchecked
            {
                int hash = 17;
                foreach (var b in entries.Values)
                {
                    hash = hash * 31 + b.TerrainI;
                    hash = hash * 31 + b.TerrainJ;
                    hash = hash * 31 + b.BuildingDefId;
                    hash = hash * 31 + (b.Flags & CoopProtocol.BuildingFlagInstant);
                    if ((b.Flags & CoopProtocol.BuildingFlagInstant) == 0)
                        hash = hash * 31 + b.BuildingStage;
                }
                return hash;
            }
        }

        public static int TerrainFingerprint(TerrainTilePayload[] tiles)
        {
            // Identity, elevation and traits affect buildability. Exploration,
            // animations and local UI state do not participate in this comparison.
            int total = 0;
            unchecked
            {
                foreach (var tile in tiles)
                {
                    int h = (tile.TerrainI * 397 + tile.TerrainJ) * 397 + tile.DefId;
                    h = h * 397 + tile.Height.GetHashCode();
                    int traits = 0;
                    if (tile.AdditionalDefIds != null)
                        foreach (int id in tile.AdditionalDefIds)
                            traits += id * (id + 31);
                    h = h * 397 + traits;
                    total += h ^ (h * 16777619);
                }
            }
            return total;
        }

        public static string ExplainRejection(bool occupied, bool road, bool requirements, bool buildable)
        {
            if (occupied) return "Tile occupied";
            if (!road) return "Check road access";
            if (!buildable) return "Unsuitable terrain";
            if (!requirements) return "Building requirements not met";
            return "Placement unavailable";
        }
    }

    // Request a fresh authoritative snapshot instead of replaying stale changes
    // from a previous loading screen. Two mismatches tolerate in-flight updates.
    internal sealed class MapRepair
    {
        private int _misses;
        private bool _requested;
        private float _nextAllowed;

        public void Observe(int host, int local)
        {
            _misses = host == local ? 0 : _misses + 1;
            if (_misses >= 2)
                Request();
        }

        public void Request() => _requested = true;

        public bool TakeRequest(float now, bool safe)
        {
            if (!_requested || !safe || now < _nextAllowed)
                return false;
            _requested = false;
            _misses = 0;
            _nextAllowed = now + 12f;
            return true;
        }

        public void Reset()
        {
            _misses = 0;
            _requested = false;
            _nextAllowed = 0f;
        }
    }
}
