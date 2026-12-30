using WirelessBatteryMonitor.Models;

namespace WirelessBatteryMonitor.Services.Tools;

public enum CatAnimationState
{
    Idle = 0,
    Walk = 1,
    Run = 2,
    Sit = 3,
    Sleep = 4,
    WakeUp = 5,
    LeftPaw = 6,
    RightPaw = 7,
    BothPaws = 8,
    DragStretch = 9,
    Roll = 10,
    Meow = 11,
    Purr = 12,
    DizzyFlop = 13,
    Loading = 14
}

/// <summary>
/// Pure, deterministic 60+ FPS state machine for the interactive Cat Cursor ("Кот-курсор").
/// Drives 8-direction heading, walk/run gait, left/right/middle click paw reactions, drag stretch,
/// scroll roll, volume MEOW!, gentle-shake purr + hearts, hard-shake dizzy flop + stars,
/// busy loading indicator, and idle sit/sleep/wake-up transitions.
/// </summary>
public sealed class CatCursorEngine
{
    private readonly Queue<(double Time, double Speed)> _shakeReversals = new();

    private bool _hasLastPos;
    private double _lastX;
    private double _lastY;
    private double _smoothVx;
    private double _smoothVy;
    private double _lastMoveSignX;

    private bool _prevLeftDown;
    private bool _prevRightDown;
    private bool _prevMiddleDown;
    private double _leftDownDist;

    private double _idleSeconds;
    private double _actionRemaining;
    private CatAnimationState _activeAction = CatAnimationState.Idle;
    private bool _wasSleeping;

    private double _blinkTimer = 2.8;

    public CatAnimationState State { get; private set; } = CatAnimationState.Idle;
    public double AnimTime { get; private set; }
    public double StateTime { get; private set; }
    public double HeadingX { get; private set; } = 0.65;
    public double HeadingY { get; private set; } = 0.35;
    public double Speed { get; private set; }
    public double RollAngle { get; private set; }
    public double RollDirection { get; private set; } = 1.0;
    public double BlinkAmount { get; private set; }
    public double PawTapProgress => _activeAction is CatAnimationState.LeftPaw or CatAnimationState.RightPaw or CatAnimationState.BothPaws
        ? Math.Clamp(StateTime / 0.35, 0.0, 1.0)
        : 0.0;

    public void TriggerMeow(double durationSec = 1.45)
    {
        SetAction(CatAnimationState.Meow, durationSec);
    }

    public void TriggerPreviewState(CatAnimationState state, double durationSec = 2.2)
    {
        if (state == CatAnimationState.Walk)
        {
            _activeAction = CatAnimationState.Idle;
            _actionRemaining = 0;
            Speed = 240;
            HeadingX = 0.85;
            HeadingY = 0.22;
            TransitionTo(CatAnimationState.Walk);
            _activeAction = CatAnimationState.Walk;
            _actionRemaining = durationSec;
            return;
        }

        if (state == CatAnimationState.Run)
        {
            Speed = 900;
            HeadingX = 0.95;
            HeadingY = 0.1;
            SetAction(CatAnimationState.Run, durationSec);
            return;
        }

        if (state == CatAnimationState.Roll)
        {
            RollDirection = 1.0;
            SetAction(CatAnimationState.Roll, durationSec);
            return;
        }

        SetAction(state, durationSec);
    }

    public void Update(
        double dt,
        double cursorX,
        double cursorY,
        bool leftDown,
        bool rightDown,
        bool middleDown,
        int wheelDelta,
        bool isSystemBusy,
        CatCursorSettings settings)
    {
        dt = Math.Clamp(dt, 0.001, 0.1);
        AnimTime += dt;
        StateTime += dt;

        // Blink animation (~every 3.2-4.8s)
        _blinkTimer -= dt;
        if (_blinkTimer <= 0)
        {
            BlinkAmount = 1.0;
            if (_blinkTimer <= -0.14)
            {
                BlinkAmount = 0.0;
                _blinkTimer = 3.2 + (AnimTime * 1.37 % 1.8);
            }
        }
        else
        {
            BlinkAmount = 0.0;
        }

        double dx = 0;
        double dy = 0;
        if (_hasLastPos)
        {
            dx = cursorX - _lastX;
            dy = cursorY - _lastY;
        }
        _hasLastPos = true;
        _lastX = cursorX;
        _lastY = cursorY;

        double instVx = dx / dt;
        double instVy = dy / dt;
        double blend = 1.0 - Math.Exp(-dt * 18.0);
        _smoothVx += (instVx - _smoothVx) * blend;
        _smoothVy += (instVy - _smoothVy) * blend;
        double dist = double.Hypot(dx, dy);
        Speed = double.Hypot(_smoothVx, _smoothVy);

        if (Speed > 32.0)
        {
            double nx = _smoothVx / Speed;
            double ny = _smoothVy / Speed;
            double hBlend = 1.0 - Math.Exp(-dt * 14.0);
            HeadingX += (nx - HeadingX) * hBlend;
            HeadingY += (ny - HeadingY) * hBlend;
            double hl = double.Hypot(HeadingX, HeadingY);
            if (hl > 0.01)
            {
                HeadingX /= hl;
                HeadingY /= hl;
            }
        }

        // Track shake direction reversals (gentle -> Purr, hard -> DizzyFlop)
        if (settings.ReactToShakes && Math.Abs(dx) > 4.5)
        {
            double sign = Math.Sign(dx);
            if (_lastMoveSignX != 0 && sign != _lastMoveSignX)
            {
                _shakeReversals.Enqueue((AnimTime, Math.Abs(instVx)));
            }
            _lastMoveSignX = sign;
        }

        while (_shakeReversals.Count > 0 && AnimTime - _shakeReversals.Peek().Time > 0.50)
            _shakeReversals.Dequeue();

        if (settings.ReactToShakes && _shakeReversals.Count >= 3 &&
            _activeAction != CatAnimationState.DizzyFlop)
        {
            double avgSpeed = _shakeReversals.Average(r => r.Speed);
            if (_shakeReversals.Count >= 5 && avgSpeed > 950)
            {
                _shakeReversals.Clear();
                SetAction(CatAnimationState.DizzyFlop, 1.85);
            }
            else if (_shakeReversals.Count >= 4 && avgSpeed is >= 180 and <= 950 &&
                     _activeAction != CatAnimationState.Purr)
            {
                _shakeReversals.Clear();
                SetAction(CatAnimationState.Purr, 1.55);
            }
        }

        // Click edges & drag distance
        bool leftPressed = leftDown && !_prevLeftDown;
        bool rightPressed = rightDown && !_prevRightDown;
        bool middlePressed = middleDown && !_prevMiddleDown;
        _prevLeftDown = leftDown;
        _prevRightDown = rightDown;
        _prevMiddleDown = middleDown;

        if (leftDown)
            _leftDownDist += dist;
        else
            _leftDownDist = 0;

        if (middlePressed)
        {
            SetAction(CatAnimationState.BothPaws, 0.52);
        }
        else if (rightPressed)
        {
            SetAction(CatAnimationState.RightPaw, 0.42);
        }
        else if (leftPressed)
        {
            SetAction(CatAnimationState.LeftPaw, 0.36);
        }

        if (wheelDelta != 0)
        {
            RollDirection = wheelDelta > 0 ? -1.0 : 1.0;
            SetAction(CatAnimationState.Roll, 0.55);
        }

        // Roll spin integration
        if (State == CatAnimationState.Roll || _activeAction == CatAnimationState.Roll)
        {
            RollAngle = (RollAngle + dt * 620.0 * RollDirection) % 360.0;
        }

        // Active timed one-shot reaction takes priority
        if (_actionRemaining > 0)
        {
            _actionRemaining -= dt;
            TransitionTo(_activeAction);
            if (_actionRemaining <= 0)
            {
                _activeAction = CatAnimationState.Idle;
                _actionRemaining = 0;
            }
            return;
        }

        // Dragging while holding left mouse button
        if (leftDown && _leftDownDist > 16.0)
        {
            _idleSeconds = 0;
            _wasSleeping = false;
            TransitionTo(CatAnimationState.DragStretch);
            return;
        }

        // Movement states (Walk / Run / WakeUp from Sleep)
        if (Speed > 38.0 || dist > 2.2)
        {
            _idleSeconds = 0;
            if (_wasSleeping)
            {
                _wasSleeping = false;
                SetAction(CatAnimationState.WakeUp, 0.52);
                return;
            }

            TransitionTo(Speed > 660.0 ? CatAnimationState.Run : CatAnimationState.Walk);
            return;
        }

        // Stationary states
        _idleSeconds += dt;

        if (isSystemBusy)
        {
            TransitionTo(CatAnimationState.Loading);
            return;
        }

        if (settings.SleepWhenIdle && _idleSeconds >= 7.2)
        {
            _wasSleeping = true;
            TransitionTo(CatAnimationState.Sleep);
            return;
        }

        if (_idleSeconds >= 1.8)
        {
            TransitionTo(CatAnimationState.Sit);
            return;
        }

        TransitionTo(CatAnimationState.Idle);
    }

    private void SetAction(CatAnimationState state, double durationSec)
    {
        _activeAction = state;
        _actionRemaining = durationSec;
        _idleSeconds = 0;
        if (state != CatAnimationState.Sleep)
            _wasSleeping = false;
        TransitionTo(state);
    }

    private void TransitionTo(CatAnimationState next)
    {
        if (State != next)
        {
            State = next;
            StateTime = 0;
        }
    }
}
