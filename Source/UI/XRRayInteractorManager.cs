using System;
using RepoXR.Assets;
using RepoXR.Input;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Readers;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.Interactors.Visuals;

namespace RepoXR.UI;

public class XRRayInteractorManager : MonoBehaviour
{
    public static XRRayInteractorManager? Instance { get; private set; }

    private XRRayInteractor leftInteractor;
    private XRRayInteractor rightInteractor;
    private LineRenderer leftRenderer;
    private LineRenderer rightRenderer;

    private ActiveController activeController;

    private void Awake()
    {
        Instance = this;

        (leftInteractor, leftRenderer) = CreateInteractorController("Left");
        (rightInteractor, rightRenderer) = CreateInteractorController("Right");

        // Reference mode: the reader's embedded actions are unused, the referenced asset actions are the real ones
        leftPress = UIPress(leftInteractor);
        rightPress = UIPress(rightInteractor);
        leftPress.performed += LeftControllerPressed;
        rightPress.performed += RightControllerPressed;

        UpdateActiveController(ActiveController.Right);
    }

    private void OnDestroy()
    {
        Instance = null;

        // Unsubscribe from the cached actions: the interactors can already be destroyed when the game quits
        if (leftPress != null) leftPress.performed -= LeftControllerPressed;
        if (rightPress != null) rightPress.performed -= RightControllerPressed;
    }

    private InputAction? leftPress;
    private InputAction? rightPress;

    private static InputAction UIPress(XRRayInteractor interactor) =>
        interactor.uiPressInput.inputActionReferencePerformed.action;

    /// <summary>
    /// UI press of the hand that is pointing. Pressing the other hand's trigger makes that hand active first
    /// (performed callback), so either trigger clicks.
    /// </summary>
    public InputAction ActiveUIPress => UIPress(GetActiveInteractor());

    public void SetVisible(bool visible)
    {
        leftInteractor.GetComponent<XRInteractorLineVisual>().enabled = visible;
        rightInteractor.GetComponent<XRInteractorLineVisual>().enabled = visible;
    }

    public void SetLineSortingOrder(int sortingOrder)
    {
        leftRenderer.sortingOrder = sortingOrder;
        rightRenderer.sortingOrder = sortingOrder;
    }
    
    private void LeftControllerPressed(InputAction.CallbackContext obj)
    {
        UpdateActiveController(ActiveController.Left);
    }

    private void RightControllerPressed(InputAction.CallbackContext obj)
    {
        UpdateActiveController(ActiveController.Right);
    }

    public Vector2 GetUIHitPosition(RectTransform? rect)
    {
        var interactor = GetActiveInteractor();
        if (!interactor.TryGetCurrentUIRaycastResult(out var result))
            return Vector2.one * -1000;

        var target = rect is null ? result.gameObject.transform : rect.transform;

        // Same frame as UIGetRectTransformPositionOnCanvas: the menu page. R.E.P.O. 0.5 no longer keeps pages at
        // the canvas origin, so canvas-local positions would be offset.
        var frame = target.GetComponentInParent<MenuPage>()?.transform ?? target.GetComponentInParent<Canvas>().transform;

        var local = frame.InverseTransformPoint(result.worldPosition);
        return new Vector2(local.x, local.y);
    }

    public RectTransform GetUIHitRectTransform()
    {
        var interactor = GetActiveInteractor();
        return !interactor.TryGetCurrentUIRaycastResult(out var result)
            ? HUDCanvas.instance.GetComponent<RectTransform>()
            : result.gameObject.GetComponent<RectTransform>();
    }

    public bool GetTriggerDown()
    {
        return UIPress(GetActiveInteractor()).WasPressedThisFrame();
    }

    public bool GetTriggerButton()
    {
        return UIPress(GetActiveInteractor()).IsPressed();
    }

    public float GetUIScrollX()
    {
        return GetActiveInteractor().uiScrollInput.ReadValue().x;
    }

    public float GetUIScrollY()
    {
        return GetActiveInteractor().uiScrollInput.ReadValue().y;
    }

    private void UpdateActiveController(ActiveController newValue)
    {
        activeController = newValue;
        
        var oldInteractor = newValue == ActiveController.Left ? rightInteractor : leftInteractor;
        var newInteractor = newValue == ActiveController.Left ? leftInteractor : rightInteractor;

        var oldVisual = oldInteractor.GetComponent<XRInteractorLineVisual>();
        var newVisual = newInteractor.GetComponent<XRInteractorLineVisual>();

        oldVisual.lineLength = 1;
        newVisual.lineLength = 20;

        oldVisual.invalidColorGradient = oldVisual.validColorGradient = new Gradient
        {
            mode = GradientMode.Blend,
            alphaKeys =
            [
                new GradientAlphaKey(0.05f, 0),
                new GradientAlphaKey(0.05f, 0.8f),
                new GradientAlphaKey(0f, 1),
            ],
            colorKeys =
            [
                new GradientColorKey(Color.white, 0),
                new GradientColorKey(Color.white, 1)
            ]
        };
        
        newVisual.invalidColorGradient = new Gradient
        {
            mode = GradientMode.Blend,
            alphaKeys =
            [
                new GradientAlphaKey(0.2f, 0),
                new GradientAlphaKey(0.2f, 1),
            ],
            colorKeys =
            [
                new GradientColorKey(Color.white, 0),
                new GradientColorKey(Color.white, 1)
            ]
        };
        
        newVisual.validColorGradient = new Gradient
        {
            mode = GradientMode.Blend,
            alphaKeys =
            [
                new GradientAlphaKey(1, 0),
                new GradientAlphaKey(1, 1),
            ],
            colorKeys =
            [
                new GradientColorKey(Color.white, 0),
                new GradientColorKey(Color.white, 1)
            ]
        };
    }

    public XRRayInteractor GetActiveInteractor()
    {
        return activeController switch
        {
            ActiveController.Left => leftInteractor,
            ActiveController.Right => rightInteractor,
            _ => throw new ArgumentOutOfRangeException()
        };
    }

    private (XRRayInteractor, LineRenderer) CreateInteractorController(string hand)
    {
        var go = new GameObject($"{hand} Controller")
        {
            transform =
            {
                parent = transform
            },
            layer = 5
        };

        // Inactive while configuring, so the interactor's OnEnable sees the inputs below
        go.SetActive(false);

        AddTracking(go.AddComponent<TrackedPoseDriver>(), hand);
        var interactor = go.AddComponent<XRRayInteractor>();
        var visual = go.AddComponent<XRInteractorLineVisual>();
        var renderer = go.GetComponent<LineRenderer>();
        
        interactor.raycastMask = 1 << 5;

        visual.lineBendRatio = 1;
        visual.invalidColorGradient = new Gradient
        {
            mode = GradientMode.Blend,
            alphaKeys =
            [
                new GradientAlphaKey(0.1f, 0),
                new GradientAlphaKey(0.1f, 1),
            ],
            colorKeys =
            [
                new GradientColorKey(Color.white, 0),
                new GradientColorKey(Color.white, 1)
            ]
        };
        visual.enabled = true;
        visual.lineLength = 20;
        renderer.sortingOrder = 4;

        renderer.material = AssetCollection.DefaultLine;

        // XRI 3 replaced ActionBasedController: the pose comes from a TrackedPoseDriver, the buttons from input readers
        interactor.selectInput = Button(hand, "Select");
        interactor.activateInput = Button(hand, "Activate");
        interactor.uiPressInput = Button(hand, "UI Press");
        interactor.uiScrollInput = Value<Vector2>(hand, "UI Scroll");

        go.SetActive(true);

        return (interactor, renderer);
    }

    private static void AddTracking(TrackedPoseDriver driver, string hand)
    {
        var left = hand == "Left";
        driver.positionInput = Utils.SharedInput(left ? Actions.Instance.LeftHandPosition : Actions.Instance.RightHandPosition);
        driver.rotationInput = Utils.SharedInput(left ? Actions.Instance.LeftHandRotation : Actions.Instance.RightHandRotation);
        driver.trackingStateInput = Utils.SharedInput(left ? Actions.Instance.LeftHandTrackingState : Actions.Instance.RightHandTrackingState);
    }

    private static InputAction XRAction(string hand, string name)
    {
        // Readers in InputActionReference mode don't enable the action themselves (ActionBasedController used to)
        var action = AssetCollection.DefaultXRActions.FindAction($"{hand}/{name}", true);
        action.Enable();
        return action;
    }

    private static XRInputButtonReader Button(string hand, string name) => new()
    {
        inputSourceMode = XRInputButtonReader.InputSourceMode.InputActionReference,
        inputActionReferencePerformed = InputActionReference.Create(XRAction(hand, name)),
        inputActionReferenceValue = InputActionReference.Create(XRAction(hand, $"{name} Value"))
    };

    private static XRInputValueReader<T> Value<T>(string hand, string name) where T : struct => new()
    {
        inputSourceMode = XRInputValueReader.InputSourceMode.InputActionReference,
        inputActionReference = InputActionReference.Create(XRAction(hand, name))
    };

    private enum ActiveController
    {
        Left,
        Right
    }
}