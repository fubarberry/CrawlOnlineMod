using System;
using System.Collections.Generic;

namespace CrawlOnline.Net
{
    public static class NetConstants
    {
        public const string MOD_VERSION = "0.2.3";
        public const uint PROTOCOL_MAGIC = 0x4352574Cu; // "CRWL"
        public const ushort PROTOCOL_VERSION = 8;
        public const int MAX_PLAYERS = 4;
        public const int CHANNEL_RELIABLE = 0;
        public const int CHANNEL_UNRELIABLE = 1;
        public const int DEFAULT_LOCAL_PORT = 27055;
        public const int MAX_INPUT_REDUNDANCY = 5;
        public const int MAX_HOST_INPUT_REDUNDANCY = 4;
        public const int MAX_SNAPSHOT_ENEMIES = 16;
    }

    public enum BotDifficulty : byte
    {
        VeryEasy = 0,
        Easy = 1,
        Medium = 2,
        Normal = 3,
        Hard = 4
    }

    public static class BotDifficultyTuning
    {
        public const int PresetCount = 5;

        public static BotDifficulty Clamp(byte raw)
        {
            if (raw < PresetCount) return (BotDifficulty)raw;
            return BotDifficulty.Easy;
        }

        public static BotDifficulty Step(BotDifficulty current, int delta)
        {
            int next = ((int)current + delta) % PresetCount;
            if (next < 0) next += PresetCount;
            return (BotDifficulty)next;
        }

        public static string GetDisplayName(BotDifficulty d)
        {
            switch (d)
            {
                case BotDifficulty.VeryEasy: return "Very Easy";
                case BotDifficulty.Easy: return "Easy";
                case BotDifficulty.Medium: return "Medium";
                case BotDifficulty.Normal: return "Normal (Vanilla)";
                case BotDifficulty.Hard: return "Hard";
                default: return "Easy";
            }
        }

        public static float GetDamageDealtMultiplier(BotDifficulty d)
        {
            switch (d)
            {
                case BotDifficulty.VeryEasy: return 0.50f;
                case BotDifficulty.Easy: return 0.65f;
                case BotDifficulty.Medium: return 0.80f;
                case BotDifficulty.Normal: return 1.00f;
                case BotDifficulty.Hard: return 1.10f;
                default: return 0.65f;
            }
        }

        public static float GetDamageTakenMultiplier(BotDifficulty d)
        {
            switch (d)
            {
                case BotDifficulty.VeryEasy: return 1.50f;
                case BotDifficulty.Easy: return 1.30f;
                case BotDifficulty.Medium: return 1.15f;
                case BotDifficulty.Normal: return 1.00f;
                case BotDifficulty.Hard: return 0.90f;
                default: return 1.30f;
            }
        }

        public static float GetMoveSpeedMultiplier(BotDifficulty d)
        {
            switch (d)
            {
                case BotDifficulty.VeryEasy: return 0.82f;
                case BotDifficulty.Easy: return 0.88f;
                case BotDifficulty.Medium: return 0.94f;
                case BotDifficulty.Normal: return 1.00f;
                case BotDifficulty.Hard: return 1.00f;
                default: return 0.88f;
            }
        }

        public static int GetCrawlNativeLevel(BotDifficulty d)
        {
            switch (d)
            {
                case BotDifficulty.VeryEasy:
                case BotDifficulty.Easy:
                    return 0; // SystemBot.eDifficulty.Easy
                case BotDifficulty.Medium:
                case BotDifficulty.Normal:
                    return 1; // SystemBot.eDifficulty.Normal
                case BotDifficulty.Hard:
                    return 2; // SystemBot.eDifficulty.Hard
                default:
                    return 0;
            }
        }

        public static string GetSummary(BotDifficulty d)
        {
            switch (d)
            {
                case BotDifficulty.VeryEasy: return "50% dmg dealt · 150% dmg taken · 82% speed";
                case BotDifficulty.Easy: return "65% dmg dealt · 130% dmg taken · 88% speed";
                case BotDifficulty.Medium: return "80% dmg dealt · 115% dmg taken · 94% speed";
                case BotDifficulty.Normal: return "100% dmg · 100% taken · 100% speed (Vanilla)";
                case BotDifficulty.Hard: return "110% dmg dealt · 90% dmg taken · 100% speed";
                default: return "65% dmg dealt · 130% dmg taken · 88% speed";
            }
        }
    }

    public enum PacketType : byte
    {
        None = 0,
        // Handshake & Lobby
        C2S_Hello = 1,
        S2C_Welcome = 2,
        S2C_LobbyRoster = 3,
        C2S_LobbyReady = 4,
        S2C_StartMatch = 5,
        // Scene & Map Sync
        S2C_LoadScene = 10,
        C2S_SceneLoaded = 11,
        S2C_MapCheck = 12,
        S2C_MapBlueprint = 13,
        // Input Sync
        C2S_ClientInput = 20,
        S2C_AllInputs = 21,
        // Host-Authoritative World Reconciliation
        S2C_WorldSnapshot = 30,
        S2C_HealthEvent = 31,
        S2C_PlayerStatsSync = 32,
        S2C_HeroChanged = 33,
        S2C_RoomStateSync = 34,
        S2C_PauseState = 35,
        S2C_SpawnMonster = 36,
        S2C_EvolveSync = 37,
        S2C_SpawnFodder = 38,
        // Diagnostics
        Ping = 40,
        Pong = 41
    }

    /// <summary>
    /// Button bit indices matching Crawl's eInput enum:
    /// Left=0, Right=1, Up=2, Down=3, Action=4, Alt=5, Start=6.
    /// </summary>
    public static class InputBits
    {
        public const byte Left = 1 << 0;
        public const byte Right = 1 << 1;
        public const byte Up = 1 << 2;
        public const byte Down = 1 << 3;
        public const byte Action = 1 << 4;
        public const byte Alt = 1 << 5;
        public const byte Start = 1 << 6;
    }

    public struct InputFrame
    {
        public uint Tick;
        public byte Buttons;
        public short MoveX;
        public short MoveY;

        public static InputFrame FromAxes(uint tick, byte buttons, float x, float y)
        {
            if (x > 1f) x = 1f;
            else if (x < -1f) x = -1f;
            if (y > 1f) y = 1f;
            else if (y < -1f) y = -1f;

            InputFrame f;
            f.Tick = tick;
            f.Buttons = buttons;
            f.MoveX = (short)(x * 32767f);
            f.MoveY = (short)(y * 32767f);
            return f;
        }

        public float GetAxisX()
        {
            return MoveX / 32767f;
        }

        public float GetAxisY()
        {
            return MoveY / 32767f;
        }

        public void Write(NetWriter w)
        {
            w.WriteUInt(Tick);
            w.WriteByte(Buttons);
            w.WriteShort(MoveX);
            w.WriteShort(MoveY);
        }

        public static InputFrame Read(NetReader r)
        {
            InputFrame f;
            f.Tick = r.ReadUInt();
            f.Buttons = r.ReadByte();
            f.MoveX = r.ReadShort();
            f.MoveY = r.ReadShort();
            return f;
        }
    }

    public struct BundledTickFrames
    {
        public uint ServerTick;
        public InputFrame[] SlotFrames;
    }

    public struct RosterSlotData
    {
        public byte SlotIndex;
        public ulong PeerId;
        public string DisplayName;
        public bool Occupied;
        public bool IsBot;
        public bool IsHost;
        public bool IsReady;
        public short PingMs;

        public void Write(NetWriter w)
        {
            w.WriteByte(SlotIndex);
            w.WriteULong(PeerId);
            w.WriteString(DisplayName ?? string.Empty);
            byte flags = 0;
            if (Occupied) flags |= 1;
            if (IsBot) flags |= 2;
            if (IsHost) flags |= 4;
            if (IsReady) flags |= 8;
            w.WriteByte(flags);
            w.WriteShort(PingMs);
        }

        public static RosterSlotData Read(NetReader r)
        {
            RosterSlotData s;
            s.SlotIndex = r.ReadByte();
            s.PeerId = r.ReadULong();
            s.DisplayName = r.ReadString();
            byte flags = r.ReadByte();
            s.Occupied = (flags & 1) != 0;
            s.IsBot = (flags & 2) != 0;
            s.IsHost = (flags & 4) != 0;
            s.IsReady = (flags & 8) != 0;
            s.PingMs = r.ReadShort();
            return s;
        }
    }

    public struct PlayerSnapshot
    {
        public byte SlotIndex;
        public bool Active;
        public bool IsHero;
        public bool IsAlive;
        public bool IsInhabiting;
        public float PosX;
        public float PosY;
        public float VelX;
        public float VelY;
        public float FaceAngle;
        public float Hp;
        public float MaxHp;

        public void Write(NetWriter w)
        {
            w.WriteByte(SlotIndex);
            byte flags = 0;
            if (Active) flags |= 1;
            if (IsHero) flags |= 2;
            if (IsAlive) flags |= 4;
            if (IsInhabiting) flags |= 8;
            w.WriteByte(flags);
            if (!Active) return;
            w.WriteFloat(PosX);
            w.WriteFloat(PosY);
            w.WriteFloat(VelX);
            w.WriteFloat(VelY);
            w.WriteFloat(FaceAngle);
            w.WriteFloat(Hp);
            w.WriteFloat(MaxHp);
        }

        public static PlayerSnapshot Read(NetReader r)
        {
            PlayerSnapshot p = new PlayerSnapshot();
            p.SlotIndex = r.ReadByte();
            byte flags = r.ReadByte();
            p.Active = (flags & 1) != 0;
            p.IsHero = (flags & 2) != 0;
            p.IsAlive = (flags & 4) != 0;
            p.IsInhabiting = (flags & 8) != 0;
            if (!p.Active) return p;
            p.PosX = r.ReadFloat();
            p.PosY = r.ReadFloat();
            p.VelX = r.ReadFloat();
            p.VelY = r.ReadFloat();
            p.FaceAngle = r.ReadFloat();
            p.Hp = r.ReadFloat();
            p.MaxHp = r.ReadFloat();
            return p;
        }
    }

    public struct EnemySnapshot
    {
        public int EntityKey;
        public string PrefabName;
        public float PosX;
        public float PosY;
        public float Hp;
        public float MaxHp;

        public void Write(NetWriter w)
        {
            w.WriteInt(EntityKey);
            w.WriteString(PrefabName ?? string.Empty);
            w.WriteFloat(PosX);
            w.WriteFloat(PosY);
            w.WriteFloat(Hp);
            w.WriteFloat(MaxHp);
        }

        public static EnemySnapshot Read(NetReader r)
        {
            EnemySnapshot e;
            e.EntityKey = r.ReadInt();
            e.PrefabName = r.ReadString();
            e.PosX = r.ReadFloat();
            e.PosY = r.ReadFloat();
            e.Hp = r.ReadFloat();
            e.MaxHp = r.ReadFloat();
            return e;
        }
    }

    public struct PlayerStatsSnapshot
    {
        public byte SlotIndex;
        public bool Active;
        public bool IsHero;
        public bool IsAlive;
        public float GoldEarned;
        public float GoldSpent;
        public float VitaeEarned;
        public float VitaeSpent;
        public float FavourEarned;
        public float FavourSpent;
        public float EctoplasmEarned;
        public float EctoplasmSpent;
        public float XPEarned;
        public float XPSpent;
        public float Level;
        public float BossAttempts;
        public float Vitality;
        public float Strength;
        public float Dexterity;
        public float Wisdom;
        public float Charisma;

        public void Write(NetWriter w)
        {
            w.WriteByte(SlotIndex);
            byte flags = 0;
            if (Active) flags |= 1;
            if (IsHero) flags |= 2;
            if (IsAlive) flags |= 4;
            w.WriteByte(flags);
            if (!Active) return;
            w.WriteFloat(GoldEarned);
            w.WriteFloat(GoldSpent);
            w.WriteFloat(VitaeEarned);
            w.WriteFloat(VitaeSpent);
            w.WriteFloat(FavourEarned);
            w.WriteFloat(FavourSpent);
            w.WriteFloat(EctoplasmEarned);
            w.WriteFloat(EctoplasmSpent);
            w.WriteFloat(XPEarned);
            w.WriteFloat(XPSpent);
            w.WriteFloat(Level);
            w.WriteFloat(BossAttempts);
            w.WriteFloat(Vitality);
            w.WriteFloat(Strength);
            w.WriteFloat(Dexterity);
            w.WriteFloat(Wisdom);
            w.WriteFloat(Charisma);
        }

        public static PlayerStatsSnapshot Read(NetReader r)
        {
            PlayerStatsSnapshot s = new PlayerStatsSnapshot();
            s.SlotIndex = r.ReadByte();
            byte flags = r.ReadByte();
            s.Active = (flags & 1) != 0;
            s.IsHero = (flags & 2) != 0;
            s.IsAlive = (flags & 4) != 0;
            if (!s.Active) return s;
            s.GoldEarned = r.ReadFloat();
            s.GoldSpent = r.ReadFloat();
            s.VitaeEarned = r.ReadFloat();
            s.VitaeSpent = r.ReadFloat();
            s.FavourEarned = r.ReadFloat();
            s.FavourSpent = r.ReadFloat();
            s.EctoplasmEarned = r.ReadFloat();
            s.EctoplasmSpent = r.ReadFloat();
            s.XPEarned = r.ReadFloat();
            s.XPSpent = r.ReadFloat();
            s.Level = r.ReadFloat();
            s.BossAttempts = r.ReadFloat();
            s.Vitality = r.ReadFloat();
            s.Strength = r.ReadFloat();
            s.Dexterity = r.ReadFloat();
            s.Wisdom = r.ReadFloat();
            s.Charisma = r.ReadFloat();
            return s;
        }
    }

    public struct MapRoomEntry
    {
        public short ParentIndex;
        public short ParentDoorIndex;
        public byte Depth;
        public string PrefabName;
        public bool IsStairs;
        public bool IsPortal;
        public bool IsStore;
        public float StairsX;
        public float StairsY;

        public void Write(NetWriter w)
        {
            w.WriteShort(ParentIndex);
            w.WriteShort(ParentDoorIndex);
            w.WriteByte(Depth);
            w.WriteString(PrefabName ?? string.Empty);
            byte flags = 0;
            if (IsStairs) flags |= 1;
            if (IsPortal) flags |= 2;
            if (IsStore) flags |= 4;
            w.WriteByte(flags);
            if (IsStairs)
            {
                w.WriteFloat(StairsX);
                w.WriteFloat(StairsY);
            }
        }

        public static MapRoomEntry Read(NetReader r)
        {
            MapRoomEntry e = new MapRoomEntry();
            e.ParentIndex = r.ReadShort();
            e.ParentDoorIndex = r.ReadShort();
            e.Depth = r.ReadByte();
            e.PrefabName = r.ReadString();
            byte flags = r.ReadByte();
            e.IsStairs = (flags & 1) != 0;
            e.IsPortal = (flags & 2) != 0;
            e.IsStore = (flags & 4) != 0;
            if (e.IsStairs)
            {
                e.StairsX = r.ReadFloat();
                e.StairsY = r.ReadFloat();
            }
            return e;
        }
    }

    public sealed class MapBlueprintData
    {
        public int LevelIndex;
        public string EnvName;
        public string NextEnvName;
        public MapRoomEntry[] Rooms;
    }

    public struct EvolvePlayerSync
    {
        public byte SlotIndex;
        public bool Active;
        public string StateName;
        public short MainMenuItem;
        public short EvolveMenuItem;
        public string Monster0;
        public string Monster1;
        public string Monster2;

        public void Write(NetWriter w)
        {
            w.WriteByte(SlotIndex);
            w.WriteBool(Active);
            if (!Active) return;
            w.WriteString(StateName ?? string.Empty);
            w.WriteShort(MainMenuItem);
            w.WriteShort(EvolveMenuItem);
            w.WriteString(Monster0 ?? string.Empty);
            w.WriteString(Monster1 ?? string.Empty);
            w.WriteString(Monster2 ?? string.Empty);
        }

        public static EvolvePlayerSync Read(NetReader r)
        {
            EvolvePlayerSync e = new EvolvePlayerSync();
            e.SlotIndex = r.ReadByte();
            e.Active = r.ReadBool();
            if (!e.Active) return e;
            e.StateName = r.ReadString();
            e.MainMenuItem = r.ReadShort();
            e.EvolveMenuItem = r.ReadShort();
            e.Monster0 = r.ReadString();
            e.Monster1 = r.ReadString();
            e.Monster2 = r.ReadString();
            return e;
        }
    }

    public static class NetProtocol
    {
        public static byte[] BuildHeader(PacketType type, out NetWriter writer, int capacity = 256)
        {
            writer = new NetWriter(capacity);
            writer.WriteUInt(NetConstants.PROTOCOL_MAGIC);
            writer.WriteByte((byte)type);
            return null;
        }

        public static bool TryReadHeader(byte[] data, int offset, int length, out PacketType type, out NetReader reader)
        {
            type = PacketType.None;
            reader = null;
            if (data == null || length < 5) return false;
            NetReader r = new NetReader(data, offset, length);
            uint magic = r.ReadUInt();
            if (magic != NetConstants.PROTOCOL_MAGIC) return false;
            type = (PacketType)r.ReadByte();
            reader = r;
            return true;
        }

        public static byte[] WriteHello(string modVersion, ushort protocolVersion, string playerName)
        {
            NetWriter w;
            BuildHeader(PacketType.C2S_Hello, out w, 64);
            w.WriteString(modVersion ?? string.Empty);
            w.WriteUShort(protocolVersion);
            w.WriteString(playerName ?? string.Empty);
            return w.ToArray();
        }

        public static void ReadHello(NetReader r, out string modVersion, out ushort protocolVersion, out string playerName)
        {
            modVersion = r.ReadString();
            protocolVersion = r.ReadUShort();
            playerName = r.ReadString();
        }

        public static byte[] WriteWelcome(bool accepted, string reason, byte assignedSlot, int sessionSeed)
        {
            NetWriter w;
            BuildHeader(PacketType.S2C_Welcome, out w, 64);
            w.WriteBool(accepted);
            w.WriteString(reason ?? string.Empty);
            w.WriteByte(assignedSlot);
            w.WriteInt(sessionSeed);
            return w.ToArray();
        }

        public static void ReadWelcome(NetReader r, out bool accepted, out string reason, out byte assignedSlot, out int sessionSeed)
        {
            accepted = r.ReadBool();
            reason = r.ReadString();
            assignedSlot = r.ReadByte();
            sessionSeed = r.ReadInt();
        }

        public static byte[] WriteRoster(RosterSlotData[] slots, bool inGame, BotDifficulty botDifficulty)
        {
            NetWriter w;
            BuildHeader(PacketType.S2C_LobbyRoster, out w, 256);
            w.WriteBool(inGame);
            w.WriteByte((byte)botDifficulty);
            byte count = slots != null ? (byte)Math.Min(slots.Length, NetConstants.MAX_PLAYERS) : (byte)0;
            w.WriteByte(count);
            for (int i = 0; i < count; i++)
            {
                slots[i].Write(w);
            }
            return w.ToArray();
        }

        public static void ReadRoster(NetReader r, out RosterSlotData[] slots, out bool inGame, out BotDifficulty botDifficulty)
        {
            inGame = r.ReadBool();
            botDifficulty = BotDifficultyTuning.Clamp(r.ReadByte());
            byte count = r.ReadByte();
            if (count > NetConstants.MAX_PLAYERS) count = NetConstants.MAX_PLAYERS;
            slots = new RosterSlotData[count];
            for (int i = 0; i < count; i++)
            {
                slots[i] = RosterSlotData.Read(r);
            }
        }

        public static byte[] WriteLobbyReady(bool ready)
        {
            NetWriter w;
            BuildHeader(PacketType.C2S_LobbyReady, out w, 16);
            w.WriteBool(ready);
            return w.ToArray();
        }

        public static bool ReadLobbyReady(NetReader r)
        {
            return r.ReadBool();
        }

        public static byte[] WriteStartMatch(int masterSeed, RosterSlotData[] slots, string startScene, BotDifficulty botDifficulty)
        {
            NetWriter w;
            BuildHeader(PacketType.S2C_StartMatch, out w, 256);
            w.WriteInt(masterSeed);
            w.WriteString(startScene ?? "SceneGame");
            w.WriteByte((byte)botDifficulty);
            byte count = slots != null ? (byte)Math.Min(slots.Length, NetConstants.MAX_PLAYERS) : (byte)0;
            w.WriteByte(count);
            for (int i = 0; i < count; i++)
            {
                slots[i].Write(w);
            }
            return w.ToArray();
        }

        public static void ReadStartMatch(NetReader r, out int masterSeed, out string startScene, out RosterSlotData[] slots, out BotDifficulty botDifficulty)
        {
            masterSeed = r.ReadInt();
            startScene = r.ReadString();
            botDifficulty = BotDifficultyTuning.Clamp(r.ReadByte());
            byte count = r.ReadByte();
            if (count > NetConstants.MAX_PLAYERS) count = NetConstants.MAX_PLAYERS;
            slots = new RosterSlotData[count];
            for (int i = 0; i < count; i++)
            {
                slots[i] = RosterSlotData.Read(r);
            }
        }

        public static byte[] WriteLoadScene(string sceneName, int rngSeed, int levelIndex)
        {
            NetWriter w;
            BuildHeader(PacketType.S2C_LoadScene, out w, 64);
            w.WriteString(sceneName ?? string.Empty);
            w.WriteInt(rngSeed);
            w.WriteInt(levelIndex);
            return w.ToArray();
        }

        public static void ReadLoadScene(NetReader r, out string sceneName, out int rngSeed, out int levelIndex)
        {
            sceneName = r.ReadString();
            rngSeed = r.ReadInt();
            levelIndex = r.ReadInt();
        }

        public static byte[] WriteSceneLoaded(string sceneName)
        {
            NetWriter w;
            BuildHeader(PacketType.C2S_SceneLoaded, out w, 64);
            w.WriteString(sceneName ?? string.Empty);
            return w.ToArray();
        }

        public static string ReadSceneLoaded(NetReader r)
        {
            return r.ReadString();
        }

        public static byte[] WriteMapCheck(int levelIndex, int roomCount, int layoutHash)
        {
            NetWriter w;
            BuildHeader(PacketType.S2C_MapCheck, out w, 32);
            w.WriteInt(levelIndex);
            w.WriteInt(roomCount);
            w.WriteInt(layoutHash);
            return w.ToArray();
        }

        public static void ReadMapCheck(NetReader r, out int levelIndex, out int roomCount, out int layoutHash)
        {
            levelIndex = r.ReadInt();
            roomCount = r.ReadInt();
            layoutHash = r.ReadInt();
        }

        public static byte[] WriteMapBlueprint(MapBlueprintData bp)
        {
            NetWriter w;
            BuildHeader(PacketType.S2C_MapBlueprint, out w, 512);
            w.WriteInt(bp.LevelIndex);
            w.WriteString(bp.EnvName ?? string.Empty);
            w.WriteString(bp.NextEnvName ?? string.Empty);
            int count = bp.Rooms != null ? Math.Min(bp.Rooms.Length, 255) : 0;
            w.WriteByte((byte)count);
            for (int i = 0; i < count; i++)
            {
                bp.Rooms[i].Write(w);
            }
            return w.ToArray();
        }

        public static MapBlueprintData ReadMapBlueprint(NetReader r)
        {
            MapBlueprintData bp = new MapBlueprintData();
            bp.LevelIndex = r.ReadInt();
            bp.EnvName = r.ReadString();
            bp.NextEnvName = r.ReadString();
            int count = r.ReadByte();
            bp.Rooms = new MapRoomEntry[count];
            for (int i = 0; i < count; i++)
            {
                bp.Rooms[i] = MapRoomEntry.Read(r);
            }
            return bp;
        }

        public static byte[] WriteClientInput(byte slotIndex, InputFrame[] frames, int count)
        {
            NetWriter w;
            BuildHeader(PacketType.C2S_ClientInput, out w, 64);
            w.WriteByte(slotIndex);
            if (count > NetConstants.MAX_INPUT_REDUNDANCY) count = NetConstants.MAX_INPUT_REDUNDANCY;
            if (count < 0) count = 0;
            w.WriteByte((byte)count);
            for (int i = 0; i < count; i++)
            {
                frames[i].Write(w);
            }
            return w.ToArray();
        }

        public static void ReadClientInput(NetReader r, out byte slotIndex, out InputFrame[] frames)
        {
            slotIndex = r.ReadByte();
            byte count = r.ReadByte();
            if (count > NetConstants.MAX_INPUT_REDUNDANCY) count = NetConstants.MAX_INPUT_REDUNDANCY;
            frames = new InputFrame[count];
            for (int i = 0; i < count; i++)
            {
                frames[i] = InputFrame.Read(r);
            }
        }

        public static byte[] WriteAllInputs(BundledTickFrames[] bundles, int count, byte slotMask)
        {
            NetWriter w;
            BuildHeader(PacketType.S2C_AllInputs, out w, 128);
            if (count > NetConstants.MAX_HOST_INPUT_REDUNDANCY) count = NetConstants.MAX_HOST_INPUT_REDUNDANCY;
            if (count < 0) count = 0;
            w.WriteByte((byte)count);
            w.WriteByte(slotMask);
            for (int b = 0; b < count; b++)
            {
                w.WriteUInt(bundles[b].ServerTick);
                InputFrame[] slotFrames = bundles[b].SlotFrames;
                for (int s = 0; s < NetConstants.MAX_PLAYERS; s++)
                {
                    if ((slotMask & (1 << s)) == 0) continue;
                    InputFrame f = (slotFrames != null && s < slotFrames.Length) ? slotFrames[s] : new InputFrame();
                    w.WriteByte(f.Buttons);
                    w.WriteShort(f.MoveX);
                    w.WriteShort(f.MoveY);
                }
            }
            return w.ToArray();
        }

        public static void ReadAllInputs(NetReader r, out byte slotMask, out BundledTickFrames[] bundles)
        {
            byte count = r.ReadByte();
            if (count > NetConstants.MAX_HOST_INPUT_REDUNDANCY) count = NetConstants.MAX_HOST_INPUT_REDUNDANCY;
            slotMask = r.ReadByte();
            bundles = new BundledTickFrames[count];
            for (int b = 0; b < count; b++)
            {
                uint tick = r.ReadUInt();
                InputFrame[] slots = new InputFrame[NetConstants.MAX_PLAYERS];
                for (int s = 0; s < NetConstants.MAX_PLAYERS; s++)
                {
                    if ((slotMask & (1 << s)) == 0) continue;
                    InputFrame f;
                    f.Tick = tick;
                    f.Buttons = r.ReadByte();
                    f.MoveX = r.ReadShort();
                    f.MoveY = r.ReadShort();
                    slots[s] = f;
                }
                bundles[b] = new BundledTickFrames { ServerTick = tick, SlotFrames = slots };
            }
        }

        public static byte[] WriteWorldSnapshot(uint tick, int roomHash, PlayerSnapshot[] players, List<EnemySnapshot> enemies)
        {
            NetWriter w;
            BuildHeader(PacketType.S2C_WorldSnapshot, out w, 512);
            w.WriteUInt(tick);
            w.WriteInt(roomHash);
            byte pCount = players != null ? (byte)Math.Min(players.Length, NetConstants.MAX_PLAYERS) : (byte)0;
            w.WriteByte(pCount);
            for (int i = 0; i < pCount; i++)
            {
                players[i].Write(w);
            }
            byte eCount = enemies != null ? (byte)Math.Min(enemies.Count, NetConstants.MAX_SNAPSHOT_ENEMIES) : (byte)0;
            w.WriteByte(eCount);
            for (int i = 0; i < eCount; i++)
            {
                enemies[i].Write(w);
            }
            return w.ToArray();
        }

        public static void ReadWorldSnapshot(NetReader r, out uint tick, out int roomHash, out PlayerSnapshot[] players, out EnemySnapshot[] enemies)
        {
            tick = r.ReadUInt();
            roomHash = r.ReadInt();
            byte pCount = r.ReadByte();
            if (pCount > NetConstants.MAX_PLAYERS) pCount = NetConstants.MAX_PLAYERS;
            players = new PlayerSnapshot[pCount];
            for (int i = 0; i < pCount; i++)
            {
                players[i] = PlayerSnapshot.Read(r);
            }
            byte eCount = r.ReadByte();
            if (eCount > NetConstants.MAX_SNAPSHOT_ENEMIES) eCount = NetConstants.MAX_SNAPSHOT_ENEMIES;
            enemies = new EnemySnapshot[eCount];
            for (int i = 0; i < eCount; i++)
            {
                enemies[i] = EnemySnapshot.Read(r);
            }
        }

        public static byte[] WriteHealthEvent(bool isPlayer, int targetId, string prefabName, float posX, float posY, float newHp, float maxHp, bool isKill, int attackerSlot)
        {
            NetWriter w;
            BuildHeader(PacketType.S2C_HealthEvent, out w, 64);
            byte flags = 0;
            if (isPlayer) flags |= 1;
            if (isKill) flags |= 2;
            w.WriteByte(flags);
            w.WriteInt(targetId);
            w.WriteString(prefabName ?? string.Empty);
            w.WriteFloat(posX);
            w.WriteFloat(posY);
            w.WriteFloat(newHp);
            w.WriteFloat(maxHp);
            w.WriteShort((short)attackerSlot);
            return w.ToArray();
        }

        public static void ReadHealthEvent(NetReader r, out bool isPlayer, out int targetId, out string prefabName, out float posX, out float posY, out float newHp, out float maxHp, out bool isKill, out int attackerSlot)
        {
            byte flags = r.ReadByte();
            isPlayer = (flags & 1) != 0;
            isKill = (flags & 2) != 0;
            targetId = r.ReadInt();
            prefabName = r.ReadString();
            posX = r.ReadFloat();
            posY = r.ReadFloat();
            newHp = r.ReadFloat();
            maxHp = r.ReadFloat();
            attackerSlot = r.ReadShort();
        }

        public static byte[] WritePlayerStatsSync(PlayerStatsSnapshot[] stats)
        {
            NetWriter w;
            BuildHeader(PacketType.S2C_PlayerStatsSync, out w, 320);
            byte count = stats != null ? (byte)Math.Min(stats.Length, NetConstants.MAX_PLAYERS) : (byte)0;
            w.WriteByte(count);
            for (int i = 0; i < count; i++)
            {
                stats[i].Write(w);
            }
            return w.ToArray();
        }

        public static PlayerStatsSnapshot[] ReadPlayerStatsSync(NetReader r)
        {
            byte count = r.ReadByte();
            if (count > NetConstants.MAX_PLAYERS) count = NetConstants.MAX_PLAYERS;
            PlayerStatsSnapshot[] arr = new PlayerStatsSnapshot[count];
            for (int i = 0; i < count; i++)
            {
                arr[i] = PlayerStatsSnapshot.Read(r);
            }
            return arr;
        }

        public static byte[] WriteHeroChanged(byte heroSlot)
        {
            NetWriter w;
            BuildHeader(PacketType.S2C_HeroChanged, out w, 16);
            w.WriteByte(heroSlot);
            return w.ToArray();
        }

        public static byte ReadHeroChanged(NetReader r)
        {
            return r.ReadByte();
        }

        public static byte[] WriteRoomStateSync(int roomHash, bool doorsLocked, bool encounterEnded)
        {
            NetWriter w;
            BuildHeader(PacketType.S2C_RoomStateSync, out w, 24);
            w.WriteInt(roomHash);
            byte flags = 0;
            if (doorsLocked) flags |= 1;
            if (encounterEnded) flags |= 2;
            w.WriteByte(flags);
            return w.ToArray();
        }

        public static void ReadRoomStateSync(NetReader r, out int roomHash, out bool doorsLocked, out bool encounterEnded)
        {
            roomHash = r.ReadInt();
            byte flags = r.ReadByte();
            doorsLocked = (flags & 1) != 0;
            encounterEnded = (flags & 2) != 0;
        }

        public static byte[] WritePauseState(bool paused, int requestedBySlot)
        {
            NetWriter w;
            BuildHeader(PacketType.S2C_PauseState, out w, 16);
            w.WriteBool(paused);
            w.WriteShort((short)requestedBySlot);
            return w.ToArray();
        }

        public static void ReadPauseState(NetReader r, out bool paused, out int requestedBySlot)
        {
            paused = r.ReadBool();
            requestedBySlot = r.ReadShort();
        }

        public static byte[] WriteSpawnMonster(byte playerSlot, string monsterPrefabName, float posX, float posY, bool flipMonster)
        {
            NetWriter w;
            BuildHeader(PacketType.S2C_SpawnMonster, out w, 64);
            w.WriteByte(playerSlot);
            w.WriteString(monsterPrefabName ?? string.Empty);
            w.WriteFloat(posX);
            w.WriteFloat(posY);
            w.WriteBool(flipMonster);
            return w.ToArray();
        }

        public static void ReadSpawnMonster(NetReader r, out byte playerSlot, out string monsterPrefabName, out float posX, out float posY, out bool flipMonster)
        {
            playerSlot = r.ReadByte();
            monsterPrefabName = r.ReadString();
            posX = r.ReadFloat();
            posY = r.ReadFloat();
            flipMonster = r.ReadBool();
        }

        public static byte[] WriteEvolveSync(EvolvePlayerSync[] players)
        {
            NetWriter w;
            BuildHeader(PacketType.S2C_EvolveSync, out w, 256);
            byte count = players != null ? (byte)Math.Min(players.Length, NetConstants.MAX_PLAYERS) : (byte)0;
            w.WriteByte(count);
            for (int i = 0; i < count; i++)
            {
                players[i].Write(w);
            }
            return w.ToArray();
        }

        public static EvolvePlayerSync[] ReadEvolveSync(NetReader r)
        {
            byte count = r.ReadByte();
            if (count > NetConstants.MAX_PLAYERS) count = NetConstants.MAX_PLAYERS;
            EvolvePlayerSync[] arr = new EvolvePlayerSync[count];
            for (int i = 0; i < count; i++)
            {
                arr[i] = EvolvePlayerSync.Read(r);
            }
            return arr;
        }

        public static byte[] WriteSpawnFodder(byte ownerSlot, int entityKey, string prefabName, float posX, float posY)
        {
            NetWriter w;
            BuildHeader(PacketType.S2C_SpawnFodder, out w, 64);
            w.WriteByte(ownerSlot);
            w.WriteInt(entityKey);
            w.WriteString(prefabName ?? string.Empty);
            w.WriteFloat(posX);
            w.WriteFloat(posY);
            return w.ToArray();
        }

        public static void ReadSpawnFodder(NetReader r, out byte ownerSlot, out int entityKey, out string prefabName, out float posX, out float posY)
        {
            ownerSlot = r.ReadByte();
            entityKey = r.ReadInt();
            prefabName = r.ReadString();
            posX = r.ReadFloat();
            posY = r.ReadFloat();
        }

        public static byte[] WritePing(uint seq, float senderTime)
        {
            NetWriter w;
            BuildHeader(PacketType.Ping, out w, 16);
            w.WriteUInt(seq);
            w.WriteFloat(senderTime);
            return w.ToArray();
        }

        public static byte[] WritePong(uint seq, float senderTime)
        {
            NetWriter w;
            BuildHeader(PacketType.Pong, out w, 16);
            w.WriteUInt(seq);
            w.WriteFloat(senderTime);
            return w.ToArray();
        }

        public static void ReadPingPong(NetReader r, out uint seq, out float senderTime)
        {
            seq = r.ReadUInt();
            senderTime = r.ReadFloat();
        }
    }
}
