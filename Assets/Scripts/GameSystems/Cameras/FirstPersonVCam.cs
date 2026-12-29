using MoSimCore.BaseClasses;
using Unity.Cinemachine;
using UnityEngine;

namespace GameSystems.Cameras
{
    public class FirstPersonVCam : BaseVCamScript
    {
        public CinemachineThirdPersonFollow Follow { get; private set; }

        private bool _isFlipped;
        public override bool IsFlipped => _isFlipped;

        private Transform _stabilizedTarget;

        /// <summary>Where the camera sits before the player's offset: a little further back and higher than the rig was built.</summary>
        private float _baseDistance;
        private float _baseArm;
        private bool _baseCaptured;

        private void Start()
        {
            CaptureBase();

            _stabilizedTarget = new GameObject("FP_StabilizedTarget").transform;
        }

        private void OnDestroy()
        {
            if (_stabilizedTarget != null)
                Destroy(_stabilizedTarget.gameObject);
        }

        private void Update()
        {
            if (TargetRobot == null || _stabilizedTarget == null) return;

            _stabilizedTarget.position = TargetRobot.position;
            var fwd = TargetRobot.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude > 0.001f)
                _stabilizedTarget.rotation = Quaternion.LookRotation(_isFlipped ? -fwd.normalized : fwd.normalized, Vector3.up);

            if (Vcam != null && Vcam.Follow != _stabilizedTarget)
            {
                Vcam.Follow = _stabilizedTarget;
                Vcam.LookAt = _stabilizedTarget;
            }
        }

        public override void SetCameraTarget(Transform target)
        {
            if (target == null)
            {
                Debug.LogError("Target is null");
                return;
            }
            TargetRobot = target;
            if (Vcam == null)
            {
                Debug.LogError("Virtual Camera is not assigned.");
                Vcam = GetComponent<CinemachineCamera>();
                if (Vcam == null)
                {
                    Debug.LogError("CinemachineCamera component not found on this GameObject.");
                    return;
                }
            }
            Vcam.Follow = _stabilizedTarget != null ? _stabilizedTarget : target;
            Vcam.LookAt = _stabilizedTarget != null ? _stabilizedTarget : target;
        }

        /// <summary>Moves the camera further back and higher than it sits by default, in metres. A flipped camera stays flipped.</summary>
        public void SetOffset(float further, float higher)
        {
            if (!CaptureBase()) return;

            Follow.CameraDistance = _baseDistance + further;
            Follow.VerticalArmLength = _baseArm + higher;
        }

        private bool CaptureBase()
        {
            if (_baseCaptured) return true;

            Follow = GetComponent<CinemachineThirdPersonFollow>();
            if (Follow == null) return false;

            _baseDistance = Follow.CameraDistance + 0.25f;
            _baseArm = Follow.VerticalArmLength + 0.25f;
            Follow.CameraDistance = _baseDistance;
            Follow.VerticalArmLength = _baseArm;
            _baseCaptured = true;
            return true;
        }

        /// <summary>
        /// Looks back at the robot from in front of it. The target the rig follows is turned round, so the
        /// camera sits as far ahead as it sat behind. (Pushing the shoulder forward, as this used to, left the
        /// camera behind the robot.)
        /// </summary>
        public override void FlipCamera()
        {
            _isFlipped = !_isFlipped;
        }
    }
}
