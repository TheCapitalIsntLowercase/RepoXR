using RepoXR.Input;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;

namespace RepoXR.Player.Camera;

public class VRCameraTracker : TrackedPoseDriver
{
    protected override void Awake()
    {
        base.Awake();

        positionInput = Utils.SharedInput(Actions.Instance.HeadPosition);
        rotationInput = Utils.SharedInput(Actions.Instance.HeadRotation);
        trackingStateInput = Utils.SharedInput(Actions.Instance.HeadTrackingState);
    }

    protected override void SetLocalTransform(Vector3 newPosition, Quaternion newRotation)
    {
        var rotation = newRotation;

        if (VRCameraAim.instance is { } aim)
            rotation = aim.rotationXZ * rotation;

        base.SetLocalTransform(newPosition, rotation);
    }
}