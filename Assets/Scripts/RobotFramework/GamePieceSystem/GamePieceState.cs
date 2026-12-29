using System;
using UnityEngine;

namespace RobotFramework.GamePieceSystem
{
    [Serializable]
    public class GamePieceState
    {
        /// <summary>
        /// Should be a lowercase copy of the variable name
        /// </summary>
        public string name;

        /// <summary>
        /// should not match the state of another state that handles the same game piece
        /// </summary>
        public int stateNum;
        
        /// <summary>
        /// inch/sec
        /// </summary>
        public float stateMoveSpeed;

        [Min(0f), Tooltip("How quickly the piece picks up speed in inches per second squared. Zero uses the move speed immediately.")]
        public float maxAcceleration;

        [Min(0f), Tooltip("How quickly the piece brakes on the final leg in inches per second squared. Zero stops immediately on arrival.")]
        public float deceleration;

        /// <summary>
        /// The location to target
        /// </summary>
        public Transform stateTarget;

        /// <summary>
        /// if true it will not teleport to target at the end of the execution. NOTE: not using this without immediately moving to a new state will result in detachment
        /// </summary>
        public bool smoothHandoff;
        
        /// <summary>
        /// deg/sec
        /// </summary>
        public float angularSpeed;

        /// <summary>
        /// Optional volume around <see cref="stateTarget"/> that the piece is allowed to rest
        /// anywhere inside. Left unset (the default) the piece drives to the exact target, which is
        /// the behaviour every existing mod already has.
        /// </summary>
        public GamePieceRegion allowedRegion;

        /// <summary>
        /// Script-side authoring for the allowed region, for mods that build their states in code
        /// instead of the Scene view editor. Returns this state so calls can be chained.
        /// </summary>
        public GamePieceState SetAllowedRegion(GamePieceRegion region)
        {
            allowedRegion = region;
            return this;
        }

        /// <summary>Allows the piece anywhere in a box of this full size, in inches, around the target.</summary>
        public GamePieceState SetAllowedBox(Vector3 sizeInches, Vector3 centerInches = default) =>
            SetAllowedRegion(GamePieceRegion.FromBox(sizeInches, centerInches));

        /// <summary>Allows the piece anywhere within this radius, in inches, of the target.</summary>
        public GamePieceState SetAllowedSphere(float radiusInches, Vector3 centerInches = default) =>
            SetAllowedRegion(GamePieceRegion.FromSphere(radiusInches, centerInches));

        /// <summary>Drops the allowed region, restoring the exact-point behaviour.</summary>
        public GamePieceState ClearAllowedRegion() => SetAllowedRegion(GamePieceRegion.None);
    } 
}
