using System;
using System.Collections.Generic;
using System.IO;

namespace DotAgeCoop.Net
{
    // Independent of the morning ACK barrier. An explicit empty entry means
    // "no workers here". A missing tile is never an instruction to clear it.
    internal sealed class DaytimeState
    {
        internal struct Site
        {
            public PipOrderPayload Order;
            public bool Built;
            public int Cap; // -1 for buildings without a finite harvest
            public int Hitpoints, Stage;
        }

        internal struct Gem
        {
            public int Id, Current, Added;
        }

        public int Day, Turn;
        public readonly List<Site> Sites = new List<Site>();
        public readonly List<Gem> Gems = new List<Gem>();

        public byte[] Pack()
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write(Day);
            writer.Write(Turn);
            writer.Write(Gems.Count);
            foreach (var gem in Gems)
            {
                writer.Write(gem.Id);
                writer.Write(gem.Current);
                writer.Write(gem.Added);
            }
            writer.Write(Sites.Count);
            foreach (var site in Sites)
            {
                var order = site.Order;
                writer.Write(site.Built);
                writer.Write(site.Cap);
                if (site.Cap >= 0)
                {
                    writer.Write(site.Hitpoints);
                    writer.Write(site.Stage);
                }
                if (order.WorkerUids.Length == 0 && (order.Flags & PipOrderFlags.BuildingActivated) == 0)
                {
                    writer.Write(0);
                    writer.Write(order.TerrainI);
                    writer.Write(order.TerrainJ);
                    writer.Write(order.BuildingDefId);
                }
                else
                {
                    var bytes = CoopProtocol.PackPipOrder(order);
                    writer.Write(bytes.Length);
                    writer.Write(bytes);
                }
            }
            return stream.ToArray();
        }

        public static bool TryRead(byte[] bytes, int day, int turn, out DaytimeState result)
        {
            result = null;
            if (bytes == null || bytes.Length < 16 || bytes.Length > 1024 * 1024)
                return false;
            try
            {
                using var stream = new MemoryStream(bytes);
                using var reader = new BinaryReader(stream);
                var state = new DaytimeState { Day = reader.ReadInt32(), Turn = reader.ReadInt32() };
                if (state.Day != day || state.Turn != turn)
                    return false;

                int gems = reader.ReadInt32();
                if (gems < 0 || gems > 128)
                    return false;
                var ids = new HashSet<int>();
                for (int i = 0; i < gems; i++)
                {
                    var gem = new Gem { Id = reader.ReadInt32(), Current = reader.ReadInt32(), Added = reader.ReadInt32() };
                    if (!ids.Add(gem.Id) || gem.Current < 0)
                        return false;
                    state.Gems.Add(gem);
                }

                int sites = reader.ReadInt32();
                if (sites < 0 || sites > 16384)
                    return false;
                var cells = new HashSet<long>();
                var workers = new HashSet<int>();
                for (int i = 0; i < sites; i++)
                {
                    bool built = reader.ReadBoolean();
                    int cap = reader.ReadInt32();
                    int hp = cap >= 0 ? reader.ReadInt32() : 0;
                    int stage = cap >= 0 ? reader.ReadInt32() : 0;
                    int length = reader.ReadInt32();
                    if (cap < -1 || length < 0 || length > 300 || length > stream.Length - stream.Position)
                        return false;
                    PipOrderPayload order;
                    if (length == 0)
                    {
                        order = new PipOrderPayload {
                            TerrainI = reader.ReadInt32(), TerrainJ = reader.ReadInt32(),
                            BuildingDefId = reader.ReadInt32(), WorkerUids = Array.Empty<int>(),
                            ExchangeId = -1, Flags = PipOrderFlags.WorkerRoster
                        };
                    }
                    else if (!CoopProtocol.TryReadPipOrder(reader.ReadBytes(length), out order) ||
                             order.TargetKind != PipOrderTargetKind.Building ||
                             (order.Flags & PipOrderFlags.WorkerRoster) == 0 ||
                             length != 40 + 4 * order.WorkerUids.Length + (order.ActionBuildingDefId == 0 ? 0 : 4))
                        return false;

                    if (!cells.Add(((long)order.TerrainI << 32) | (uint)order.TerrainJ))
                        return false;
                    foreach (int uid in order.WorkerUids)
                        if (uid == 0 || !workers.Add(uid))
                            return false;
                    state.Sites.Add(new Site { Built = built, Cap = cap, Order = order, Hitpoints = hp, Stage = stage });
                }
                if (stream.Position != stream.Length)
                    return false;
                result = state;
                return true;
            }
            catch (EndOfStreamException) { return false; }
        }
    }
}
