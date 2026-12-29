using System;
using UnityEngine;

namespace MoSimCore.Settings
{
    /// <summary>
    /// How a driver's sticks and keys turn into robot motion: speeds, response curves, braking and the
    /// slow modes. Each keybind profile keeps one for the keyboard and one for controllers, since the
    /// two feel nothing alike.
    /// </summary>
    [Serializable]
    public class DriveTuning
    {
        public const float MinExponent = 1f;
        public const float MaxExponent = 3f;
        public const float MaxBrakeTime = 0.5f;

        /// <summary>Fractions of the robot's top speed and turn rate.</summary>
        public float MoveSpeed = 1f;
        public float TurnSpeed = 0.6f;

        /// <summary>Response curves: the input is raised to this power, so 1 is linear and higher is finer near the centre.</summary>
        public float MoveExponent = 2f;
        public float TurnExponent = 1f;

        /// <summary>Seconds to come to a stop once the driver lets go.</summary>
        public float BrakeTime;

        /// <summary>Fractions of full speed while each slow mode key is in use.</summary>
        public float SlowMode1 = 0.3f;
        public float SlowMode2 = 0.65f;
        public float SlowMode3 = 1f;

        /// <summary>Whether the slow mode keys are held or toggled; an <see cref="Enums.ActionKeyMode"/>.</summary>
        public int ActionKeyMode;

        /// <summary>Controllers only: the right stick points the robot where it is pushed rather than turning it.</summary>
        public bool TurnToHeading;

        public DriveTuning Copy() => (DriveTuning)MemberwiseClone();

        public float SlowMode(int index) => index switch
        {
            0 => SlowMode1,
            1 => SlowMode2,
            2 => SlowMode3,
            _ => 1f,
        };

        public void Clamp()
        {
            MoveSpeed = Mathf.Clamp01(MoveSpeed);
            TurnSpeed = Mathf.Clamp01(TurnSpeed);
            MoveExponent = Mathf.Clamp(MoveExponent, MinExponent, MaxExponent);
            TurnExponent = Mathf.Clamp(TurnExponent, MinExponent, MaxExponent);
            BrakeTime = Mathf.Clamp(BrakeTime, 0f, MaxBrakeTime);
            SlowMode1 = Mathf.Clamp01(SlowMode1);
            SlowMode2 = Mathf.Clamp01(SlowMode2);
            SlowMode3 = Mathf.Clamp01(SlowMode3);
            ActionKeyMode = Mathf.Clamp(ActionKeyMode, 0, (int)Enums.ActionKeyMode.Toggle);
        }
    }
}
