using System;
using UnityEngine;

namespace RobotFramework.GamePieceSystem
{
    [Serializable]
    public struct GamePieceData
    {
        public int stateNum;
        public Transform stateTarget;
        public float stateMoveSpeed;
        public float maxAcceleration;
        public float deceleration;
        public float stateAngularSpeed;
        public bool smoothHandoff;

        /// <summary>The volume around <see cref="stateTarget"/> the piece may rest anywhere inside.</summary>
        public GamePieceRegion allowedRegion;

        public GamePieceData(int num, Transform target, float moveSpeed, float angularSpeed, bool handoff)
            : this(num, target, moveSpeed, angularSpeed, handoff, GamePieceRegion.None)
        {
        }

        public GamePieceData(int num, Transform target, float moveSpeed, float angularSpeed, bool handoff,
            GamePieceRegion region)
        {
            stateNum = num;
            stateTarget = target;
            stateMoveSpeed = moveSpeed;
            maxAcceleration = 0f;
            deceleration = 0f;
            stateAngularSpeed = angularSpeed;
            smoothHandoff = handoff;
            allowedRegion = region;
        }

        internal GamePieceData(GamePieceState state)
            : this(state.stateNum, state.stateTarget, state.stateMoveSpeed, state.angularSpeed,
                state.smoothHandoff, state.allowedRegion)
        {
            maxAcceleration = state.maxAcceleration;
            deceleration = state.deceleration;
        }
    }
}
