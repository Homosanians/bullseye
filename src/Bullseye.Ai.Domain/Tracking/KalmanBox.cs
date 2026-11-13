using Bullseye.Ai.Domain.Detection;

namespace Bullseye.Ai.Domain.Tracking;

/// <summary>
/// A constant-velocity Kalman filter over a box: the centre and the size, each with a speed. Time-based:
/// the prediction moves by the seconds elapsed, never by a step count.
/// </summary>
public sealed class KalmanBox
{
    private const float MeasurementVariance = 1e-4f;   // 1 % of the frame, one sigma
    private const float AccelerationVariance = 0.25f;  // 0.5 frame/s^2, one sigma
    private const float InitialSpeedVariance = 1f;
    private const float MinSize = 0.001f;

    private Axis _cx, _cy, _w, _h;

    /// <summary>Starts at <paramref name="box"/>, seen at <paramref name="at"/>, with no speed known.</summary>
    public KalmanBox(Box box, DateTimeOffset at)
    {
        _cx = new Axis((box.X1 + box.X2) / 2f);
        _cy = new Axis((box.Y1 + box.Y2) / 2f);
        _w = new Axis(box.Width);
        _h = new Axis(box.Height);
        At = at;
    }

    /// <summary>The time the state is at.</summary>
    public DateTimeOffset At { get; private set; }

    /// <summary>The current estimate.</summary>
    public Box Box
    {
        get
        {
            float w = Math.Max(_w.Position, MinSize);
            float h = Math.Max(_h.Position, MinSize);
            return new Box(_cx.Position - (w / 2f), _cy.Position - (h / 2f), _cx.Position + (w / 2f), _cy.Position + (h / 2f));
        }
    }

    /// <summary>The centre's estimated speed, fractions of the frame per second (1k D2: autotrack predicts the target by it).</summary>
    public (float X, float Y) Velocity => (_cx.Speed, _cy.Speed);

    /// <summary>Moves the state forward to <paramref name="at"/>. A time not after the current one changes nothing.</summary>
    public void Predict(DateTimeOffset at)
    {
        if (at <= At)
        {
            return;
        }

        float dt = (float)(at - At).TotalSeconds;
        _cx.Predict(dt);
        _cy.Predict(dt);
        _w.Predict(dt);
        _h.Predict(dt);
        At = at;
    }

    /// <summary>
    /// Moves the box by the image motion of the camera's own move, as <see cref="Box.Shifted"/> does: a zoom by
    /// <paramref name="scale"/> about the middle of the picture, then a move by <paramref name="dx"/> and <paramref name="dy"/>
    /// (fractions of the frame). The speeds are multiplied by the zoom, since the object's pace looks that much larger; a pan leaves
    /// them as they are. The uncertainty stays.
    /// </summary>
    public void Shift(float dx, float dy, float scale)
    {
        if (!float.IsFinite(dx) || !float.IsFinite(dy))
        {
            throw new ArgumentOutOfRangeException(nameof(dx), "A shift must be a finite number.");
        }

        if (!float.IsFinite(scale) || scale <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(scale), scale, "A scale must be a finite number above 0.");
        }

        _cx.Position = 0.5f + (scale * (_cx.Position - 0.5f)) + dx;
        _cy.Position = 0.5f + (scale * (_cy.Position - 0.5f)) + dy;
        _w.Position *= scale;
        _h.Position *= scale;
        _cx.Speed *= scale;
        _cy.Speed *= scale;
        _w.Speed *= scale;
        _h.Speed *= scale;
    }

    /// <summary>Corrects the state, at its current time, with a measured box.</summary>
    public void Update(Box measured)
    {
        _cx.Update((measured.X1 + measured.X2) / 2f);
        _cy.Update((measured.Y1 + measured.Y2) / 2f);
        _w.Update(measured.Width);
        _h.Update(measured.Height);
    }

    private struct Axis
    {
        public float Position;
        public float Speed;
        private float _p00, _p01, _p11;

        public Axis(float position)
        {
            Position = position;
            Speed = 0f;
            _p00 = MeasurementVariance;
            _p01 = 0f;
            _p11 = InitialSpeedVariance;
        }

        public void Predict(float dt)
        {
            Position += Speed * dt;
            float p00 = _p00 + (2f * dt * _p01) + (dt * dt * _p11) + (AccelerationVariance * dt * dt * dt / 3f);
            float p01 = _p01 + (dt * _p11) + (AccelerationVariance * dt * dt / 2f);
            _p11 += AccelerationVariance * dt;
            _p00 = p00;
            _p01 = p01;
        }

        public void Update(float measured)
        {
            float s = _p00 + MeasurementVariance;
            float k0 = _p00 / s;
            float k1 = _p01 / s;
            float innovation = measured - Position;
            Position += k0 * innovation;
            Speed += k1 * innovation;
            float p01 = _p01;
            _p11 -= k1 * p01;
            _p01 = (1f - k0) * p01;
            _p00 = (1f - k0) * _p00;
        }
    }
}
