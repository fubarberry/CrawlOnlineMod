using System;
using CrawlOnline.Net;

namespace CrawlOnline.Sync
{
    public struct ResolvedInput
    {
        public byte Buttons;
        public byte ButtonsDown;
        public byte ButtonsUp;
        public float MoveX;
        public float MoveY;
        public uint Tick;
        public bool WasRepeated;
    }

    /// <summary>
    /// Pure-C# input ring buffer with redundant last-3-frame encoding and edge computation.
    /// Prevents missed or duplicated button taps under jitter or single-packet loss.
    /// </summary>
    public sealed class InputBuffer
    {
        private const int RING_SIZE = 64;

        private readonly InputFrame[] _localHistory = new InputFrame[NetConstants.MAX_INPUT_REDUNDANCY];
        private int _localCount;

        private readonly InputFrame[][] _slotRings;
        private readonly bool[][] _slotPresent;
        private readonly byte[] _lastAppliedButtons = new byte[NetConstants.MAX_PLAYERS];
        private readonly InputFrame[] _lastKnownFrame = new InputFrame[NetConstants.MAX_PLAYERS];
        private readonly uint[] _highestReceivedTick = new uint[NetConstants.MAX_PLAYERS];
        private readonly bool[] _hasReceivedAny = new bool[NetConstants.MAX_PLAYERS];

        private readonly byte[] _edgeLastButtons = new byte[NetConstants.MAX_PLAYERS];
        private readonly byte[] _pendingDown = new byte[NetConstants.MAX_PLAYERS];
        private readonly byte[] _pendingUp = new byte[NetConstants.MAX_PLAYERS];
        private readonly uint[] _edgeHighestTick = new uint[NetConstants.MAX_PLAYERS];
        private readonly bool[] _edgeInitialized = new bool[NetConstants.MAX_PLAYERS];
        private readonly InputFrame[] _edgeLatestFrame = new InputFrame[NetConstants.MAX_PLAYERS];

        public InputBuffer()
        {
            _slotRings = new InputFrame[NetConstants.MAX_PLAYERS][];
            _slotPresent = new bool[NetConstants.MAX_PLAYERS][];
            for (int i = 0; i < NetConstants.MAX_PLAYERS; i++)
            {
                _slotRings[i] = new InputFrame[RING_SIZE];
                _slotPresent[i] = new bool[RING_SIZE];
            }
        }

        public void Reset()
        {
            _localCount = 0;
            for (int i = 0; i < NetConstants.MAX_PLAYERS; i++)
            {
                _lastAppliedButtons[i] = 0;
                _lastKnownFrame[i] = new InputFrame();
                _highestReceivedTick[i] = 0;
                _hasReceivedAny[i] = false;
                _edgeLastButtons[i] = 0;
                _pendingDown[i] = 0;
                _pendingUp[i] = 0;
                _edgeHighestTick[i] = 0;
                _edgeInitialized[i] = false;
                _edgeLatestFrame[i] = new InputFrame();
                for (int j = 0; j < RING_SIZE; j++)
                {
                    _slotPresent[i][j] = false;
                }
            }
        }

        public void PushLocalFrame(InputFrame frame)
        {
            for (int i = NetConstants.MAX_INPUT_REDUNDANCY - 1; i > 0; i--)
            {
                _localHistory[i] = _localHistory[i - 1];
            }
            _localHistory[0] = frame;
            if (_localCount < NetConstants.MAX_INPUT_REDUNDANCY) _localCount++;
        }

        public int CopyRedundantLocalFrames(InputFrame[] dest)
        {
            int n = _localCount;
            if (n > dest.Length) n = dest.Length;
            for (int i = 0; i < n; i++)
            {
                dest[i] = _localHistory[i];
            }
            return n;
        }

        public void StoreSlotFrame(int slot, InputFrame frame)
        {
            if (slot < 0 || slot >= NetConstants.MAX_PLAYERS) return;
            int idx = (int)(frame.Tick % RING_SIZE);
            _slotRings[slot][idx] = frame;
            _slotPresent[slot][idx] = true;

            if (!_hasReceivedAny[slot] || frame.Tick >= _highestReceivedTick[slot])
            {
                _hasReceivedAny[slot] = true;
                _highestReceivedTick[slot] = frame.Tick;
                _lastKnownFrame[slot] = frame;
            }
        }

        public void StoreSlotFrames(int slot, InputFrame[] frames)
        {
            if (frames == null) return;
            // Store oldest-to-newest so highest tick settles cleanly
            for (int i = frames.Length - 1; i >= 0; i--)
            {
                StoreSlotFrame(slot, frames[i]);
            }
        }

        /// <summary>
        /// Ingests a frame into the slot ring and accumulates rising/falling button edges
        /// strictly for ticks newer than the last ingested edge tick.
        /// </summary>
        public void IngestFrame(int slot, InputFrame frame)
        {
            StoreSlotFrame(slot, frame);
            if (slot < 0 || slot >= NetConstants.MAX_PLAYERS) return;
            if (!_edgeInitialized[slot] || frame.Tick > _edgeHighestTick[slot])
            {
                byte prev = _edgeLastButtons[slot];
                byte curr = frame.Buttons;
                _pendingDown[slot] |= (byte)(curr & ~prev);
                _pendingUp[slot] |= (byte)(~curr & prev);
                _edgeLastButtons[slot] = curr;
                _edgeHighestTick[slot] = frame.Tick;
                _edgeInitialized[slot] = true;
                _edgeLatestFrame[slot] = frame;
            }
        }

        /// <summary>
        /// Ingests a newest-first redundant bundle oldest-to-newest, skipping already-seen ticks.
        /// </summary>
        public void IngestFrames(int slot, InputFrame[] frames)
        {
            if (frames == null) return;
            for (int i = frames.Length - 1; i >= 0; i--)
            {
                IngestFrame(slot, frames[i]);
            }
        }

        /// <summary>
        /// Returns the latest held state and any accumulated Down/Up edges, then clears pending edges
        /// so each edge fires at most once per consumer frame.
        /// </summary>
        public ResolvedInput ConsumeLatest(int slot)
        {
            ResolvedInput result = new ResolvedInput();
            if (slot < 0 || slot >= NetConstants.MAX_PLAYERS)
            {
                return result;
            }

            result.Buttons = _edgeLastButtons[slot];
            result.ButtonsDown = _pendingDown[slot];
            result.ButtonsUp = _pendingUp[slot];
            result.MoveX = _edgeLatestFrame[slot].GetAxisX();
            result.MoveY = _edgeLatestFrame[slot].GetAxisY();
            result.Tick = _edgeHighestTick[slot];
            result.WasRepeated = false;

            _pendingDown[slot] = 0;
            _pendingUp[slot] = 0;
            return result;
        }

        public bool TryGetFrame(int slot, uint tick, out InputFrame frame)
        {
            frame = new InputFrame();
            if (slot < 0 || slot >= NetConstants.MAX_PLAYERS) return false;
            int idx = (int)(tick % RING_SIZE);
            if (_slotPresent[slot][idx] && _slotRings[slot][idx].Tick == tick)
            {
                frame = _slotRings[slot][idx];
                return true;
            }
            return false;
        }

        public InputFrame GetLatestFrame(int slot)
        {
            if (slot < 0 || slot >= NetConstants.MAX_PLAYERS) return new InputFrame();
            return _lastKnownFrame[slot];
        }

        /// <summary>
        /// Resolves input for a slot at a specific tick and computes exact rising/falling button edges.
        /// If the exact tick is missing, repeats held buttons without fabricating false Down edges.
        /// </summary>
        public ResolvedInput ResolveForTick(int slot, uint tick)
        {
            ResolvedInput result = new ResolvedInput();
            result.Tick = tick;

            if (slot < 0 || slot >= NetConstants.MAX_PLAYERS)
            {
                return result;
            }

            InputFrame frame;
            if (TryGetFrame(slot, tick, out frame))
            {
                byte prev = _lastAppliedButtons[slot];
                byte curr = frame.Buttons;
                result.Buttons = curr;
                result.ButtonsDown = (byte)(curr & ~prev);
                result.ButtonsUp = (byte)(~curr & prev);
                result.MoveX = frame.GetAxisX();
                result.MoveY = frame.GetAxisY();
                result.WasRepeated = false;
                _lastAppliedButtons[slot] = curr;
                return result;
            }

            // Missing frame: hold last known state without repeating Down edges
            byte held = _lastAppliedButtons[slot];
            result.Buttons = held;
            result.ButtonsDown = 0;
            result.ButtonsUp = 0;
            result.MoveX = _lastKnownFrame[slot].GetAxisX();
            result.MoveY = _lastKnownFrame[slot].GetAxisY();
            result.WasRepeated = true;
            return result;
        }

        /// <summary>
        /// Applies an immediate frame (used when receiving host-bundled S2C_AllInputs in real time)
        /// and computes rising/falling button edges against the previous applied state for that slot.
        /// </summary>
        public ResolvedInput ApplyImmediate(int slot, InputFrame frame)
        {
            StoreSlotFrame(slot, frame);

            ResolvedInput result = new ResolvedInput();
            result.Tick = frame.Tick;

            if (slot < 0 || slot >= NetConstants.MAX_PLAYERS)
            {
                return result;
            }

            byte prev = _lastAppliedButtons[slot];
            byte curr = frame.Buttons;
            result.Buttons = curr;
            result.ButtonsDown = (byte)(curr & ~prev);
            result.ButtonsUp = (byte)(~curr & prev);
            result.MoveX = frame.GetAxisX();
            result.MoveY = frame.GetAxisY();
            result.WasRepeated = false;
            _lastAppliedButtons[slot] = curr;
            return result;
        }
    }
}
