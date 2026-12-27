using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using CrawlOnline.Net;
using CrawlOnline.Sync;
using Xunit;

namespace CrawlOnline.Tests
{
    public class NetworkingTests
    {
        [Fact]
        public void NetBuffer_RoundTripsAllPrimitiveTypes()
        {
            NetWriter w = new NetWriter(16);
            w.WriteByte(0xAB);
            w.WriteBool(true);
            w.WriteBool(false);
            w.WriteShort(-12345);
            w.WriteUShort(54321);
            w.WriteInt(-987654321);
            w.WriteUInt(3123456789u);
            w.WriteULong(0x0123456789ABCDEFUL);
            w.WriteFloat(3.14159f);
            w.WriteString("Crawl_Online_🎮");
            w.WriteString(string.Empty);

            byte[] data = w.ToArray();
            NetReader r = new NetReader(data);

            Assert.Equal((byte)0xAB, r.ReadByte());
            Assert.True(r.ReadBool());
            Assert.False(r.ReadBool());
            Assert.Equal((short)-12345, r.ReadShort());
            Assert.Equal((ushort)54321, r.ReadUShort());
            Assert.Equal(-987654321, r.ReadInt());
            Assert.Equal(3123456789u, r.ReadUInt());
            Assert.Equal(0x0123456789ABCDEFUL, r.ReadULong());
            Assert.Equal(3.14159f, r.ReadFloat(), 4);
            Assert.Equal("Crawl_Online_🎮", r.ReadString());
            Assert.Equal(string.Empty, r.ReadString());
            Assert.Equal(0, r.Remaining);
        }

        [Fact]
        public void NetProtocol_HelloWelcomeRosterStartMatch_RoundTrip()
        {
            // Hello
            byte[] hello = NetProtocol.WriteHello(NetConstants.MOD_VERSION, NetConstants.PROTOCOL_VERSION, "Alice");
            PacketType t; NetReader r;
            Assert.True(NetProtocol.TryReadHeader(hello, 0, hello.Length, out t, out r));
            Assert.Equal(PacketType.C2S_Hello, t);
            string ver, name; ushort pv;
            NetProtocol.ReadHello(r, out ver, out pv, out name);
            Assert.Equal(NetConstants.MOD_VERSION, ver);
            Assert.Equal(NetConstants.PROTOCOL_VERSION, pv);
            Assert.Equal("Alice", name);

            // Welcome
            byte[] welcome = NetProtocol.WriteWelcome(true, "OK", 2, 424242);
            Assert.True(NetProtocol.TryReadHeader(welcome, 0, welcome.Length, out t, out r));
            Assert.Equal(PacketType.S2C_Welcome, t);
            bool ok; string reason; byte slot; int seed;
            NetProtocol.ReadWelcome(r, out ok, out reason, out slot, out seed);
            Assert.True(ok);
            Assert.Equal("OK", reason);
            Assert.Equal((byte)2, slot);
            Assert.Equal(424242, seed);

            // Roster & StartMatch
            RosterSlotData[] slots = new RosterSlotData[4];
            slots[0] = new RosterSlotData { SlotIndex = 0, PeerId = 100, DisplayName = "Host", Occupied = true, IsHost = true, IsReady = true, PingMs = 0 };
            slots[1] = new RosterSlotData { SlotIndex = 1, PeerId = 200, DisplayName = "Bob", Occupied = true, IsReady = true, PingMs = 28 };
            slots[2] = new RosterSlotData { SlotIndex = 2, PeerId = 0, DisplayName = "BOT 3", Occupied = true, IsBot = true, IsReady = true };
            slots[3] = new RosterSlotData { SlotIndex = 3 };

            byte[] roster = NetProtocol.WriteRoster(slots, true, BotDifficulty.VeryEasy);
            Assert.True(NetProtocol.TryReadHeader(roster, 0, roster.Length, out t, out r));
            Assert.Equal(PacketType.S2C_LobbyRoster, t);
            RosterSlotData[] rosterSlots; bool rInGame; BotDifficulty rRosterDiff;
            NetProtocol.ReadRoster(r, out rosterSlots, out rInGame, out rRosterDiff);
            Assert.True(rInGame);
            Assert.Equal(BotDifficulty.VeryEasy, rRosterDiff);
            Assert.Equal(4, rosterSlots.Length);
            Assert.Equal("Bob", rosterSlots[1].DisplayName);
            Assert.True(rosterSlots[2].IsBot);

            byte[] start = NetProtocol.WriteStartMatch(777, slots, "SceneGame", BotDifficulty.Medium);
            Assert.True(NetProtocol.TryReadHeader(start, 0, start.Length, out t, out r));
            Assert.Equal(PacketType.S2C_StartMatch, t);
            int rSeed; string rScene; RosterSlotData[] rSlots; BotDifficulty rStartDiff;
            NetProtocol.ReadStartMatch(r, out rSeed, out rScene, out rSlots, out rStartDiff);
            Assert.Equal(777, rSeed);
            Assert.Equal("SceneGame", rScene);
            Assert.Equal(BotDifficulty.Medium, rStartDiff);
            Assert.Equal(4, rSlots.Length);
            Assert.True(rSlots[0].IsHost);
            Assert.Equal("Bob", rSlots[1].DisplayName);
            Assert.Equal((short)28, rSlots[1].PingMs);
            Assert.True(rSlots[2].IsBot);
            Assert.False(rSlots[3].Occupied);
        }

        [Fact]
        public void BotDifficultyTuning_PresetsClampAndStepping_AreValid()
        {
            Assert.True(BotDifficultyTuning.GetDamageDealtMultiplier(BotDifficulty.VeryEasy) < BotDifficultyTuning.GetDamageDealtMultiplier(BotDifficulty.Easy));
            Assert.True(BotDifficultyTuning.GetDamageDealtMultiplier(BotDifficulty.Easy) < BotDifficultyTuning.GetDamageDealtMultiplier(BotDifficulty.Medium));
            Assert.True(BotDifficultyTuning.GetDamageDealtMultiplier(BotDifficulty.Medium) < BotDifficultyTuning.GetDamageDealtMultiplier(BotDifficulty.Normal));
            Assert.True(BotDifficultyTuning.GetDamageDealtMultiplier(BotDifficulty.Normal) < BotDifficultyTuning.GetDamageDealtMultiplier(BotDifficulty.Hard));

            Assert.True(BotDifficultyTuning.GetDamageTakenMultiplier(BotDifficulty.VeryEasy) > BotDifficultyTuning.GetDamageTakenMultiplier(BotDifficulty.Easy));
            Assert.True(BotDifficultyTuning.GetDamageTakenMultiplier(BotDifficulty.Easy) > BotDifficultyTuning.GetDamageTakenMultiplier(BotDifficulty.Medium));
            Assert.True(BotDifficultyTuning.GetDamageTakenMultiplier(BotDifficulty.Medium) > BotDifficultyTuning.GetDamageTakenMultiplier(BotDifficulty.Normal));
            Assert.True(BotDifficultyTuning.GetDamageTakenMultiplier(BotDifficulty.Normal) > BotDifficultyTuning.GetDamageTakenMultiplier(BotDifficulty.Hard));

            Assert.True(BotDifficultyTuning.GetMoveSpeedMultiplier(BotDifficulty.VeryEasy) < BotDifficultyTuning.GetMoveSpeedMultiplier(BotDifficulty.Easy));
            Assert.True(BotDifficultyTuning.GetMoveSpeedMultiplier(BotDifficulty.Easy) < BotDifficultyTuning.GetMoveSpeedMultiplier(BotDifficulty.Medium));
            Assert.True(BotDifficultyTuning.GetMoveSpeedMultiplier(BotDifficulty.Medium) < BotDifficultyTuning.GetMoveSpeedMultiplier(BotDifficulty.Normal));
            Assert.Equal(1.0f, BotDifficultyTuning.GetMoveSpeedMultiplier(BotDifficulty.Normal));

            Assert.Equal(BotDifficulty.Easy, BotDifficultyTuning.Clamp(255));
            Assert.Equal(BotDifficulty.Hard, BotDifficultyTuning.Step(BotDifficulty.VeryEasy, -1));
            Assert.Equal(BotDifficulty.VeryEasy, BotDifficultyTuning.Step(BotDifficulty.Hard, 1));
        }

        [Fact]
        public void NetProtocol_WorldSnapshot_HealthEvent_StatsSync_RoundTrip()
        {
            PlayerSnapshot[] players = new PlayerSnapshot[2];
            players[0] = new PlayerSnapshot { SlotIndex = 0, Active = true, IsHero = true, IsAlive = true, PosX = 12.5f, PosY = -4.25f, VelX = 1f, VelY = -0.5f, FaceAngle = 90f, Hp = 18.5f, MaxHp = 20f };
            players[1] = new PlayerSnapshot { SlotIndex = 1, Active = false };
            List<EnemySnapshot> enemies = new List<EnemySnapshot>
            {
                new EnemySnapshot { EntityKey = 9, PrefabName = "Skeleton", PosX = 4f, PosY = 6f, Hp = 5f, MaxHp = 10f }
            };

            byte[] snap = NetProtocol.WriteWorldSnapshot(123u, 555, players, enemies);
            PacketType t; NetReader r;
            Assert.True(NetProtocol.TryReadHeader(snap, 0, snap.Length, out t, out r));
            Assert.Equal(PacketType.S2C_WorldSnapshot, t);
            uint tick; int roomHash; PlayerSnapshot[] rp; EnemySnapshot[] re;
            NetProtocol.ReadWorldSnapshot(r, out tick, out roomHash, out rp, out re);
            Assert.Equal(123u, tick);
            Assert.Equal(555, roomHash);
            Assert.Equal(2, rp.Length);
            Assert.True(rp[0].IsHero);
            Assert.Equal(18.5f, rp[0].Hp, 3);
            Assert.False(rp[1].Active);
            Assert.Single(re);
            Assert.Equal("Skeleton", re[0].PrefabName);
            Assert.Equal(9, re[0].EntityKey);

            // HealthEvent
            byte[] he = NetProtocol.WriteHealthEvent(true, 0, "Hero", 1f, 2f, 0f, 20f, true, 1);
            Assert.True(NetProtocol.TryReadHeader(he, 0, he.Length, out t, out r));
            bool isPlr, isKill; int tid, atk; string pref; float px, py, nhp, mhp;
            NetProtocol.ReadHealthEvent(r, out isPlr, out tid, out pref, out px, out py, out nhp, out mhp, out isKill, out atk);
            Assert.True(isPlr);
            Assert.True(isKill);
            Assert.Equal(0, tid);
            Assert.Equal(1, atk);

            // StatsSync
            PlayerStatsSnapshot[] stats = new PlayerStatsSnapshot[1];
            stats[0] = new PlayerStatsSnapshot { SlotIndex = 0, Active = true, IsHero = true, IsAlive = true, GoldEarned = 150, GoldSpent = 40, VitaeEarned = 12, Level = 3, Strength = 2 };
            byte[] spkt = NetProtocol.WritePlayerStatsSync(stats);
            Assert.True(NetProtocol.TryReadHeader(spkt, 0, spkt.Length, out t, out r));
            PlayerStatsSnapshot[] rs = NetProtocol.ReadPlayerStatsSync(r);
            Assert.Single(rs);
            Assert.Equal(150f, rs[0].GoldEarned);
            Assert.Equal(40f, rs[0].GoldSpent);
            Assert.Equal(3f, rs[0].Level);
        }

        [Fact]
        public void NetProtocol_InputFrames_And_AllInputs_RoundTrip()
        {
            InputFrame[] frames = new InputFrame[]
            {
                InputFrame.FromAxes(10, InputBits.Action | InputBits.Right, 1f, -0.5f),
                InputFrame.FromAxes(9, InputBits.Right, 0.8f, 0f),
                InputFrame.FromAxes(8, 0, 0f, 0f)
            };
            byte[] pkt = NetProtocol.WriteClientInput(2, frames, 3);
            PacketType t; NetReader r;
            Assert.True(NetProtocol.TryReadHeader(pkt, 0, pkt.Length, out t, out r));
            Assert.Equal(PacketType.C2S_ClientInput, t);
            byte slot; InputFrame[] rf;
            NetProtocol.ReadClientInput(r, out slot, out rf);
            Assert.Equal((byte)2, slot);
            Assert.Equal(3, rf.Length);
            Assert.Equal(10u, rf[0].Tick);
            Assert.Equal((byte)(InputBits.Action | InputBits.Right), rf[0].Buttons);
            Assert.InRange(rf[0].GetAxisX(), 0.99f, 1.0f);
            Assert.InRange(rf[0].GetAxisY(), -0.51f, -0.49f);
        }

        [Fact]
        public void InputBuffer_RedundantRecovery_And_ExactEdges()
        {
            InputBuffer buf = new InputBuffer();

            // Simulate sender producing 3 ticks
            buf.PushLocalFrame(InputFrame.FromAxes(1, 0, 0f, 0f));
            buf.PushLocalFrame(InputFrame.FromAxes(2, InputBits.Action, 1f, 0f));
            buf.PushLocalFrame(InputFrame.FromAxes(3, InputBits.Action | InputBits.Alt, 1f, 0f));

            InputFrame[] redundant = new InputFrame[3];
            int count = buf.CopyRedundantLocalFrames(redundant);
            Assert.Equal(3, count);
            Assert.Equal(3u, redundant[0].Tick);
            Assert.Equal(2u, redundant[1].Tick);
            Assert.Equal(1u, redundant[2].Tick);

            // Receiver missed packets for ticks 1 & 2, then received redundant bundle at tick 3
            InputBuffer recv = new InputBuffer();
            recv.StoreSlotFrames(1, redundant);

            ResolvedInput r1 = recv.ResolveForTick(1, 1);
            Assert.False(r1.WasRepeated);
            Assert.Equal(0, r1.ButtonsDown);

            ResolvedInput r2 = recv.ResolveForTick(1, 2);
            Assert.False(r2.WasRepeated);
            Assert.Equal(InputBits.Action, r2.ButtonsDown);
            Assert.Equal(0, r2.ButtonsUp);

            ResolvedInput r3 = recv.ResolveForTick(1, 3);
            Assert.False(r3.WasRepeated);
            Assert.Equal(InputBits.Alt, r3.ButtonsDown); // Action stayed held, only Alt is new Down edge!

            // Missing tick 4 repeats held buttons WITHOUT repeating Down edges
            ResolvedInput r4 = recv.ResolveForTick(1, 4);
            Assert.True(r4.WasRepeated);
            Assert.Equal((byte)(InputBits.Action | InputBits.Alt), r4.Buttons);
            Assert.Equal(0, r4.ButtonsDown);
            Assert.Equal(0, r4.ButtonsUp);

            // Tick 5 releases Action
            recv.StoreSlotFrame(1, InputFrame.FromAxes(5, InputBits.Alt, 0f, 0f));
            ResolvedInput r5 = recv.ResolveForTick(1, 5);
            Assert.False(r5.WasRepeated);
            Assert.Equal(InputBits.Action, r5.ButtonsUp);
            Assert.Equal(0, r5.ButtonsDown);
        }

        [Fact]
        public void InputBuffer_IngestAndConsume_NoDuplicateEdges_NoDroppedFastTaps()
        {
            InputBuffer buf = new InputBuffer();

            // First press at tick 1
            buf.IngestFrame(1, InputFrame.FromAxes(1, InputBits.Action, 1f, 0f));
            ResolvedInput c1 = buf.ConsumeLatest(1);
            Assert.Equal(InputBits.Action, c1.Buttons);
            Assert.Equal(InputBits.Action, c1.ButtonsDown);
            Assert.Equal(0, c1.ButtonsUp);

            // Second consume with no new packet: held remains, Down edge MUST be 0
            ResolvedInput c2 = buf.ConsumeLatest(1);
            Assert.Equal(InputBits.Action, c2.Buttons);
            Assert.Equal(0, c2.ButtonsDown);
            Assert.Equal(0, c2.ButtonsUp);

            // Fast tap (release then re-press then release) before next consume: BOTH Down and Up preserved
            buf.IngestFrame(1, InputFrame.FromAxes(2, 0, 0f, 0f));
            buf.IngestFrame(1, InputFrame.FromAxes(3, InputBits.Alt, 0f, 1f));
            buf.IngestFrame(1, InputFrame.FromAxes(4, 0, 0f, 1f));
            ResolvedInput c3 = buf.ConsumeLatest(1);
            Assert.Equal(0, c3.Buttons);
            Assert.Equal(InputBits.Alt, c3.ButtonsDown);
            Assert.Equal((byte)(InputBits.Action | InputBits.Alt), c3.ButtonsUp);

            // Redundant bundle containing already-seen ticks 4, 3, 2 must NOT re-fire edges
            InputFrame[] redundant = new InputFrame[]
            {
                InputFrame.FromAxes(4, 0, 0f, 1f),
                InputFrame.FromAxes(3, InputBits.Alt, 0f, 1f),
                InputFrame.FromAxes(2, 0, 0f, 0f)
            };
            buf.IngestFrames(1, redundant);
            ResolvedInput c4 = buf.ConsumeLatest(1);
            Assert.Equal(0, c4.Buttons);
            Assert.Equal(0, c4.ButtonsDown);
            Assert.Equal(0, c4.ButtonsUp);
        }

        [Fact]
        public void NetProtocol_SpawnMonster_RoundTrip()
        {
            byte[] pkt = NetProtocol.WriteSpawnMonster(2, "MonsterSpider", 123.5f, -45.25f, true);
            PacketType t; NetReader r;
            Assert.True(NetProtocol.TryReadHeader(pkt, 0, pkt.Length, out t, out r));
            Assert.Equal(PacketType.S2C_SpawnMonster, t);
            byte slot; string prefab; float px; float py; bool flip;
            NetProtocol.ReadSpawnMonster(r, out slot, out prefab, out px, out py, out flip);
            Assert.Equal((byte)2, slot);
            Assert.Equal("MonsterSpider", prefab);
            Assert.Equal(123.5f, px, 3);
            Assert.Equal(-45.25f, py, 3);
            Assert.True(flip);
        }

        [Fact]
        public void NetProtocol_MapBlueprint_RoundTrip()
        {
            MapBlueprintData bp = new MapBlueprintData
            {
                LevelIndex = 2,
                EnvName = "Crypt",
                NextEnvName = "Sewer",
                Rooms = new MapRoomEntry[]
                {
                    new MapRoomEntry { ParentIndex = -1, ParentDoorIndex = -1, Depth = 0, PrefabName = "RoomStart" },
                    new MapRoomEntry { ParentIndex = 0, ParentDoorIndex = 1, Depth = 1, PrefabName = "RoomHall", IsStairs = true, StairsX = 42.5f, StairsY = -18.25f },
                    new MapRoomEntry { ParentIndex = 1, ParentDoorIndex = 0, Depth = 2, PrefabName = "RoomPortal", IsPortal = true },
                    new MapRoomEntry { ParentIndex = 0, ParentDoorIndex = 3, Depth = 1, PrefabName = "RoomStore", IsStore = true }
                }
            };

            byte[] pkt = NetProtocol.WriteMapBlueprint(bp);
            PacketType t; NetReader r;
            Assert.True(NetProtocol.TryReadHeader(pkt, 0, pkt.Length, out t, out r));
            Assert.Equal(PacketType.S2C_MapBlueprint, t);
            MapBlueprintData decoded = NetProtocol.ReadMapBlueprint(r);

            Assert.Equal(2, decoded.LevelIndex);
            Assert.Equal("Crypt", decoded.EnvName);
            Assert.Equal("Sewer", decoded.NextEnvName);
            Assert.Equal(4, decoded.Rooms.Length);
            Assert.Equal((short)-1, decoded.Rooms[0].ParentIndex);
            Assert.Equal("RoomStart", decoded.Rooms[0].PrefabName);
            Assert.False(decoded.Rooms[0].IsStairs);
            Assert.True(decoded.Rooms[1].IsStairs);
            Assert.Equal(42.5f, decoded.Rooms[1].StairsX, 3);
            Assert.Equal(-18.25f, decoded.Rooms[1].StairsY, 3);
            Assert.True(decoded.Rooms[2].IsPortal);
            Assert.Equal((short)1, decoded.Rooms[2].ParentIndex);
            Assert.True(decoded.Rooms[3].IsStore);
            Assert.Equal((short)3, decoded.Rooms[3].ParentDoorIndex);
        }

        [Fact]
        public void UdpLocalTransport_ThreePeerLoopback_JoinRosterReliableUnreliableAndLeave()
        {
            int port = 27890 + (Process.GetCurrentProcess().Id % 1000);
            using (UdpLocalTransport host = new UdpLocalTransport())
            using (UdpLocalTransport c1 = new UdpLocalTransport())
            using (UdpLocalTransport c2 = new UdpLocalTransport())
            {
                bool hostCreated = false;
                int hostJoinedPeers = 0;
                int hostLeftPeers = 0;
                int hostReliableCount = 0;
                int hostUnreliableCount = 0;
                int c1ReliableCount = 0;
                int c2ReliableCount = 0;

                host.OnLobbyCreated += (id, ok, msg) => hostCreated = ok;
                host.OnPeerJoined += (pid, name) => hostJoinedPeers++;
                host.OnPeerLeft += (pid, name) => hostLeftPeers++;
                host.OnPacketReceived += (sender, data, len, ch) =>
                {
                    PacketType pt; NetReader nr;
                    if (!NetProtocol.TryReadHeader(data, 0, len, out pt, out nr)) return;
                    if (ch == NetConstants.CHANNEL_RELIABLE) hostReliableCount++;
                    if (ch == NetConstants.CHANNEL_UNRELIABLE) hostUnreliableCount++;
                };

                c1.OnPacketReceived += (sender, data, len, ch) =>
                {
                    if (ch == NetConstants.CHANNEL_RELIABLE) c1ReliableCount++;
                };
                c2.OnPacketReceived += (sender, data, len, ch) =>
                {
                    if (ch == NetConstants.CHANNEL_RELIABLE) c2ReliableCount++;
                };

                host.HostLocal(port, "HostP1", 4);
                Assert.True(hostCreated);

                c1.JoinLocal("127.0.0.1", port, "ClientP2");
                c2.JoinLocal("127.0.0.1", port, "ClientP3");

                PumpUntil(() => hostJoinedPeers == 2 && c1.IsInLobby && c2.IsInLobby && c1.GetLobbyMembers().Count == 3 && c2.GetLobbyMembers().Count == 3,
                    2000, host, c1, c2);

                Assert.Equal(3, host.GetLobbyMembers().Count);
                Assert.Equal(3, c1.GetLobbyMembers().Count);
                Assert.Equal(3, c2.GetLobbyMembers().Count);

                // Reliable & unreliable packets both ways
                byte[] hello = NetProtocol.WriteHello(NetConstants.MOD_VERSION, NetConstants.PROTOCOL_VERSION, "Test");
                byte[] ping = NetProtocol.WritePing(1, 0.5f);
                c1.Broadcast(hello, hello.Length, NetConstants.CHANNEL_RELIABLE, true);
                c2.Broadcast(ping, ping.Length, NetConstants.CHANNEL_UNRELIABLE, false);

                byte[] start = NetProtocol.WriteHeroChanged(1);
                host.Broadcast(start, start.Length, NetConstants.CHANNEL_RELIABLE, true);

                PumpUntil(() => hostReliableCount == 1 && hostUnreliableCount == 1 && c1ReliableCount == 1 && c2ReliableCount == 1,
                    2000, host, c1, c2);

                Assert.Equal(1, hostReliableCount);
                Assert.Equal(1, hostUnreliableCount);
                Assert.Equal(1, c1ReliableCount);
                Assert.Equal(1, c2ReliableCount);

                // Clean disconnect of c2
                c2.LeaveLobby();
                PumpUntil(() => hostLeftPeers == 1 && host.GetLobbyMembers().Count == 2 && c1.GetLobbyMembers().Count == 2,
                    2000, host, c1, c2);

                Assert.Equal(1, hostLeftPeers);
                Assert.Equal(2, host.GetLobbyMembers().Count);
                Assert.Equal(2, c1.GetLobbyMembers().Count);
            }
        }

        [Fact]
        public void UdpLocalTransport_JoinRetriesAutomaticallyWhenHostStartsLate()
        {
            int port = 28150 + (Process.GetCurrentProcess().Id % 1000);
            using (UdpLocalTransport host = new UdpLocalTransport())
            using (UdpLocalTransport client = new UdpLocalTransport())
            {
                client.JoinLocal("127.0.0.1", port, "LateClient");

                // Host doesn't start until 600ms later (initial JOIN packet was dropped)
                Thread.Sleep(600);
                host.HostLocal(port, "LateHost", 4);

                PumpUntil(() => client.IsInLobby && host.GetLobbyMembers().Count == 2, 2500, host, client);

                Assert.True(client.IsInLobby);
                Assert.Equal(2, host.GetLobbyMembers().Count);
                Assert.Equal(2, client.GetLobbyMembers().Count);
            }
        }

        [Fact]
        public void NetProtocol_AllInputs_MultiTickRedundant_RoundTrip_And_LossRecovery()
        {
            byte slotMask = (1 << 0) | (1 << 2); // P1 and P3 active
            BundledTickFrames[] tx = new BundledTickFrames[4];
            tx[0] = new BundledTickFrames { ServerTick = 14, SlotFrames = MakeSlots(0, 0, InputBits.Alt, 0.5f, 0f) };
            tx[1] = new BundledTickFrames { ServerTick = 13, SlotFrames = MakeSlots(InputBits.Action, 1f, 0, 0f, 0f) };
            tx[2] = new BundledTickFrames { ServerTick = 12, SlotFrames = MakeSlots(0, 0f, InputBits.Right, 1f, 0f) };
            tx[3] = new BundledTickFrames { ServerTick = 11, SlotFrames = MakeSlots(InputBits.Up, 0f, 0, 0f, -1f) };

            byte[] pkt = NetProtocol.WriteAllInputs(tx, 4, slotMask);
            PacketType t; NetReader r;
            Assert.True(NetProtocol.TryReadHeader(pkt, 0, pkt.Length, out t, out r));
            Assert.Equal(PacketType.S2C_AllInputs, t);

            byte rxMask; BundledTickFrames[] rx;
            NetProtocol.ReadAllInputs(r, out rxMask, out rx);
            Assert.Equal(slotMask, rxMask);
            Assert.Equal(4, rx.Length);
            Assert.Equal(14u, rx[0].ServerTick);
            Assert.Equal(11u, rx[3].ServerTick);

            // Simulate client dropping ticks 11, 12, 13 and receiving only bundle at tick 14
            InputBuffer recv = new InputBuffer();
            for (int b = rx.Length - 1; b >= 0; b--)
            {
                for (int s = 0; s < NetConstants.MAX_PLAYERS; s++)
                {
                    if ((rxMask & (1 << s)) == 0) continue;
                    recv.IngestFrame(s, rx[b].SlotFrames[s]);
                }
            }

            ResolvedInput p1 = recv.ConsumeLatest(0);
            Assert.Equal((byte)(InputBits.Up | InputBits.Action), p1.ButtonsDown);
            Assert.Equal((byte)(InputBits.Up | InputBits.Action), p1.ButtonsUp);
            Assert.Equal(0, p1.Buttons);

            ResolvedInput p3 = recv.ConsumeLatest(2);
            Assert.Equal((byte)(InputBits.Right | InputBits.Alt), p3.ButtonsDown);
            Assert.Equal(InputBits.Right, p3.ButtonsUp);
            Assert.Equal(InputBits.Alt, p3.Buttons);

            // Re-ingesting the same redundant ticks must not re-fire any edges
            for (int b = rx.Length - 1; b >= 0; b--)
            {
                for (int s = 0; s < NetConstants.MAX_PLAYERS; s++)
                {
                    if ((rxMask & (1 << s)) == 0) continue;
                    recv.IngestFrame(s, rx[b].SlotFrames[s]);
                }
            }
            ResolvedInput p1Repeat = recv.ConsumeLatest(0);
            Assert.Equal(0, p1Repeat.ButtonsDown);
            Assert.Equal(0, p1Repeat.ButtonsUp);
        }

        [Fact]
        public void InputBuffer_FiveFrameRedundancy_RecoversBurstLoss()
        {
            Assert.Equal(5, NetConstants.MAX_INPUT_REDUNDANCY);
            InputBuffer sender = new InputBuffer();
            sender.PushLocalFrame(InputFrame.FromAxes(1, 0, 0f, 0f));
            sender.PushLocalFrame(InputFrame.FromAxes(2, InputBits.Action, 1f, 0f));
            sender.PushLocalFrame(InputFrame.FromAxes(3, 0, 1f, 0f));
            sender.PushLocalFrame(InputFrame.FromAxes(4, InputBits.Alt, 0f, 1f));
            sender.PushLocalFrame(InputFrame.FromAxes(5, 0, 0f, 0f));

            InputFrame[] bundle = new InputFrame[NetConstants.MAX_INPUT_REDUNDANCY];
            int count = sender.CopyRedundantLocalFrames(bundle);
            Assert.Equal(5, count);
            Assert.Equal(5u, bundle[0].Tick);
            Assert.Equal(1u, bundle[4].Tick);

            InputBuffer receiver = new InputBuffer();
            receiver.IngestFrames(1, bundle);
            ResolvedInput ri = receiver.ConsumeLatest(1);
            Assert.Equal((byte)(InputBits.Action | InputBits.Alt), ri.ButtonsDown);
            Assert.Equal((byte)(InputBits.Action | InputBits.Alt), ri.ButtonsUp);
            Assert.Equal(0, ri.Buttons);
        }

        private static InputFrame[] MakeSlots(byte p0Btns, float p0x, byte p2Btns, float p2x, float p2y)
        {
            InputFrame[] s = new InputFrame[NetConstants.MAX_PLAYERS];
            s[0] = InputFrame.FromAxes(0, p0Btns, p0x, 0f);
            s[2] = InputFrame.FromAxes(0, p2Btns, p2x, p2y);
            return s;
        }

        [Fact]
        public void NetProtocol_EvolveSync_RoundTrip()
        {
            EvolvePlayerSync[] tx = new EvolvePlayerSync[2];
            tx[0] = new EvolvePlayerSync
            {
                SlotIndex = 0,
                Active = true,
                StateName = "Menu",
                MainMenuItem = 4,
                EvolveMenuItem = -1,
                Monster0 = "MonsterSkeleton",
                Monster1 = "MonsterImp",
                Monster2 = "MonsterBlob"
            };
            tx[1] = new EvolvePlayerSync { SlotIndex = 1, Active = false };

            byte[] pkt = NetProtocol.WriteEvolveSync(tx);
            PacketType t; NetReader r;
            Assert.True(NetProtocol.TryReadHeader(pkt, 0, pkt.Length, out t, out r));
            Assert.Equal(PacketType.S2C_EvolveSync, t);

            EvolvePlayerSync[] rx = NetProtocol.ReadEvolveSync(r);
            Assert.Equal(2, rx.Length);
            Assert.True(rx[0].Active);
            Assert.Equal((byte)0, rx[0].SlotIndex);
            Assert.Equal("Menu", rx[0].StateName);
            Assert.Equal((short)4, rx[0].MainMenuItem);
            Assert.Equal((short)-1, rx[0].EvolveMenuItem);
            Assert.Equal("MonsterSkeleton", rx[0].Monster0);
            Assert.Equal("MonsterImp", rx[0].Monster1);
            Assert.Equal("MonsterBlob", rx[0].Monster2);
            Assert.False(rx[1].Active);
            Assert.Equal((byte)1, rx[1].SlotIndex);
        }

        [Fact]
        public void NetProtocol_SpawnFodder_RoundTrip()
        {
            byte[] pkt = NetProtocol.WriteSpawnFodder(3, 42, "SlimeFodder", -12.5f, 88.25f);
            PacketType t; NetReader r;
            Assert.True(NetProtocol.TryReadHeader(pkt, 0, pkt.Length, out t, out r));
            Assert.Equal(PacketType.S2C_SpawnFodder, t);

            byte ownerSlot; int entityKey; string prefab; float px; float py;
            NetProtocol.ReadSpawnFodder(r, out ownerSlot, out entityKey, out prefab, out px, out py);
            Assert.Equal((byte)3, ownerSlot);
            Assert.Equal(42, entityKey);
            Assert.Equal("SlimeFodder", prefab);
            Assert.Equal(-12.5f, px, 3);
            Assert.Equal(88.25f, py, 3);
        }

        private static void PumpUntil(Func<bool> condition, int timeoutMs, params UdpLocalTransport[] nodes)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                for (int i = 0; i < nodes.Length; i++) nodes[i].Tick();
                if (condition()) return;
                Thread.Sleep(5);
            }
        }
    }
}
