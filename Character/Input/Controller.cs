using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace MTile
{
    public struct PlayerInput
    {
        public bool Left;
        public bool Right;
        public bool Up;
        public bool Down;
        public bool LeftClick;
        public bool RightClick;
        public Point MousePosition;
        public Vector2 MouseWorldPosition;
        // Where the cursor would be in the world if the camera were at Camera.CanonicalZoom,
        // whatever the real zoom is. Everything that measures HAND MOVEMENT (stab swipe, circle,
        // grab-throw velocity) reads this one, so window size and zoom cannot change how far a
        // hand must travel. Everything that asks what the cursor POINTS AT reads
        // MouseWorldPosition. At canonical zoom the two are the same point.
        // Unset (bots, scripts, old replays) it is MouseWorldPosition.
        public Vector2 MouseGesturePosition
        {
            readonly get => _mouseGesture ?? MouseWorldPosition;
            set => _mouseGesture = value;
        }
        private Vector2? _mouseGesture;
        public bool Space;
        public bool Shift;
        // F key. Swaps the block bar and the seed bar (PlayerCharacter, press edge). Before
        // 2026-11-19 it was unbound (it threw the sticky grenade, removed 2026-09-01 —
        // superseded by the dirt-drag move); still sampled so the input record's
        // shape stays stable for replays.
        public bool F;
        // R key. Currently unbound (it fired the laser, removed 2026-08-31); still
        // sampled so the input record's shape stays stable for replays.
        public bool R;
        // 'P' toggles the eruption planner mode. Captured as raw key state so the
        // edge-detect (toggle on press) happens deterministically inside the sim,
        // not by polling hardware mid-update.
        public bool P;
        // Block-picker number keys (1=Stone, 2=Dirt, 3=Sand, 4=Foam, 5=Spikes — the
        // spike overlay, placed onto existing solid cells). Raw key state;
        // the sim interprets them into the active block type each Step. Part of input
        // so the selection is per-player and rollback-deterministic.
        public bool Num1;
        public bool Num2;
        public bool Num3;
        public bool Num4;
        public bool Num5;
    }

    public class Controller
    {
        private const int BufferSize = 32;
        private readonly PlayerInput[] _inputBuffer = new PlayerInput[BufferSize];
        private int _currentIndex = 0;

        public PlayerInput Current => _inputBuffer[_currentIndex];

        public PlayerInput GetPrevious(int framesBack)
        {
            if (framesBack < 0 || framesBack >= BufferSize)
                framesBack = 0;

            int index = (_currentIndex - framesBack) % BufferSize;
            if (index < 0)
                index += BufferSize;

            return _inputBuffer[index];
        }

        // Used by headless simulation: advances the buffer with a scripted input instead of reading hardware.
        public void InjectInput(PlayerInput input)
        {
            _currentIndex = (_currentIndex + 1) % BufferSize;
            _inputBuffer[_currentIndex] = input;
        }

        // Snapshot hardware into a PlayerInput. Pure (no buffer mutation) so the
        // input-gather step can build the frame's input and hand it to the sim,
        // which is the only thing that advances the buffer (via InjectInput).
        // Both mouse positions are supplied by the caller because they depend on the
        // camera, which is a render-side concern.
        public static PlayerInput Poll(Vector2 mouseWorldPosition, Vector2 mouseGesturePosition)
        {
            var keyboardState = Keyboard.GetState();
            var mouseState = Mouse.GetState();

            return new PlayerInput
            {
                Left  = keyboardState.IsKeyDown(Keys.Left)  || keyboardState.IsKeyDown(Keys.A),
                Right = keyboardState.IsKeyDown(Keys.Right) || keyboardState.IsKeyDown(Keys.D),
                Up    = keyboardState.IsKeyDown(Keys.Up)    || keyboardState.IsKeyDown(Keys.W),
                Down  = keyboardState.IsKeyDown(Keys.Down)  || keyboardState.IsKeyDown(Keys.S),
                // J / I double as LMB / RMB so two-button chords (burst) work on a
                // trackpad or single-button mouse.
                LeftClick  = mouseState.LeftButton  == ButtonState.Pressed || keyboardState.IsKeyDown(Keys.J),
                RightClick = mouseState.RightButton == ButtonState.Pressed || keyboardState.IsKeyDown(Keys.I),
                MousePosition = mouseState.Position,
                MouseWorldPosition = mouseWorldPosition,
                MouseGesturePosition = mouseGesturePosition,
                Space = keyboardState.IsKeyDown(Keys.Space),
                // TEMP (screenshot session): Shift is ignored so Cmd+Shift+4 doesn't raise the
                // guard. Restore the line below and delete this one when done.
                Shift = keyboardState.IsKeyDown(Keys.LeftShift) || keyboardState.IsKeyDown(Keys.RightShift),
                // Shift = false,
                F     = keyboardState.IsKeyDown(Keys.F),
                R     = keyboardState.IsKeyDown(Keys.R),
                P     = keyboardState.IsKeyDown(Keys.P),
                Num1  = keyboardState.IsKeyDown(Keys.D1),
                Num2  = keyboardState.IsKeyDown(Keys.D2),
                Num3  = keyboardState.IsKeyDown(Keys.D3),
                Num4  = keyboardState.IsKeyDown(Keys.D4),
                Num5  = keyboardState.IsKeyDown(Keys.D5),
            };
        }

        // ── Snapshot/restore (roadmap goal 4 §E) ────────────────────────────────
        // The controller's state is its 32-frame input ring + the write cursor. The
        // ring is PlayerInput (a struct), so the array copy is a deep copy.
        public ControllerState Capture()
        {
            var ring = new PlayerInput[BufferSize];
            System.Array.Copy(_inputBuffer, ring, BufferSize);
            return new ControllerState { Ring = ring, CurrentIndex = _currentIndex };
        }

        public void Restore(in ControllerState s)
        {
            if (s.Ring != null) System.Array.Copy(s.Ring, _inputBuffer, BufferSize);
            _currentIndex = s.CurrentIndex;
        }
    }

    // Flat snapshot of a Controller's input ring + write cursor (roadmap goal 4 §E).
    public struct ControllerState
    {
        public PlayerInput[] Ring;
        public int           CurrentIndex;
    }
}

