using MoSimCore.BaseClasses;
using Unity.Cinemachine;
using UnityEngine;

namespace GameSystems.Cameras
{
    public class ThirdPersonVCam : BaseVCamScript
    {
        private CinemachinePositionComposer _composer;
        private float _baseDistance;
        private float _basePitch;
        private bool _baseCaptured;

        /// <summary>
        /// Moves the camera from where it was built to, in metres: further back (positive) or closer along
        /// the ground, and higher or lower. The pitch is worked out again so the camera still looks at the
        /// robot, and the heading is left alone so a flipped camera stays flipped.
        /// </summary>
        public void SetOffset(float further, float higher)
        {
            if (!CaptureBase()) return;

            var pitch = _basePitch * Mathf.Deg2Rad;
            var back = Mathf.Max(0.1f, _baseDistance * Mathf.Cos(pitch) + further);
            var up = _baseDistance * Mathf.Sin(pitch) + higher;
            _composer.CameraDistance = Mathf.Sqrt(back * back + up * up);

            var angles = transform.eulerAngles;
            angles.x = Mathf.Atan2(up, back) * Mathf.Rad2Deg;
            transform.eulerAngles = angles;
        }

        private bool CaptureBase()
        {
            if (_baseCaptured) return true;
            if (!TryGetComponent(out _composer)) return false;

            _baseDistance = _composer.CameraDistance;
            _basePitch = transform.eulerAngles.x;
            _baseCaptured = true;
            return true;
        }

        private void Update()
        {
            if (TargetRobot != null && Vcam != null && Vcam.Follow != TargetRobot)
            {
                Vcam.Follow = TargetRobot;
                Vcam.LookAt = TargetRobot;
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

            Vcam.Follow = target;
            Vcam.LookAt = target;
        }
    }
}