using System.Collections;
using System.Collections.Generic;
using RepoXR.Input;
using RepoXR.Player.Camera;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace RepoXR.UI;

public class MainMenu : MonoBehaviour
{
    private Camera mainCamera;
    private Canvas mainCanvas;

    private void Awake()
    {
        Actions.Instance["ResetHeight"].performed += OnResetHeight;

        if (RunManager.instance.levelCurrent == RunManager.instance.levelLobbyMenu)
            StartCoroutine(LobbyLinkCopy());
    }

    private void OnDestroy()
    {
        Actions.Instance["ResetHeight"].performed -= OnResetHeight;
    }
    
    private IEnumerator Start()
    {
        yield return null;
        
        Utils.DisableGameUIInput();
        SetupMainCamera();
        SetupMainCanvas();
        SetupControllers();
    }
    
    private void SetupMainCamera()
    {
        // Camera rendering setup
        mainCamera = CameraUtils.Instance.MainCamera;

        var topCamera = mainCamera.transform.Find("Camera Top").GetComponent<Camera>();
        topCamera.depth = 1;
        topCamera.targetTexture = null;
    }

    private void SetupMainCanvas()
    {
        mainCanvas = HUDCanvas.instance.GetComponent<Canvas>();
        mainCanvas.renderMode = RenderMode.WorldSpace;

        // TMP keeps its SDF scale in extra UV channels; a canvas that strips them draws every glyph as a solid box
        foreach (var canvas in mainCanvas.GetComponentsInChildren<Canvas>(true))
            canvas.additionalShaderChannels |= AdditionalCanvasShaderChannels.TexCoord1 |
                                               AdditionalCanvasShaderChannels.TexCoord2 |
                                               AdditionalCanvasShaderChannels.TexCoord3 |
                                               AdditionalCanvasShaderChannels.Normal |
                                               AdditionalCanvasShaderChannels.Tangent;
        mainCanvas.transform.position = new Vector3(-45, -0.75f, 6);
        mainCanvas.transform.eulerAngles = new Vector3(0, 50, 0);
        mainCanvas.transform.localScale = Vector3.one * 0.03f;
        mainCanvas.transform.Find("HUD").gameObject.AddComponent<RectMask2D>();
        
        Destroy(mainCanvas.GetComponent<GraphicRaycaster>());
        mainCanvas.gameObject.AddComponent<TrackedDeviceGraphicRaycaster>();
        
        // Remove game HUD elements
        mainCanvas.transform.Find("HUD/Game Hud").gameObject.SetActive(false);
        mainCanvas.transform.Find("HUD/Chat Local").gameObject.SetActive(false);
        
        // Set up chat
        if (RunManager.instance.levelCurrent == RunManager.instance.levelLobbyMenu)
        {
            var chat = mainCanvas.transform.Find("HUD/Chat").GetComponent<RectTransform>();
            chat.SetParent(mainCanvas.transform.Find("HUD"), false);
        }
        else
            mainCanvas.transform.Find("HUD/Chat").gameObject.SetActive(false);

        // Move top menu selection outline
        var selection = FindObjectOfType<MenuSelectionBoxTop>(true);
        selection.transform.parent.parent = selection.transform.parent.parent.parent;
    }

    private float marketingDiagTimer = 3;

    /// <summary>
    /// shortcut: one-off diagnostic for the 0.5 marketing popup text (draws glyphs as solid blocks in VR);
    /// remove once the popup is confirmed readable in the headset
    /// </summary>
    private void LateUpdate()
    {
        if (marketingDiagTimer <= 0 || !MenuPageMain.instance)
            return;

        marketingDiagTimer -= Time.deltaTime;
        if (marketingDiagTimer > 0)
            return;

        var button = MenuPageMain.instance.tutorialButton ? MenuPageMain.instance.tutorialButton.GetComponentInChildren<TMPro.TMP_Text>(true) : null;
        foreach (var text in new[] { MenuPageMain.instance.marketingTitleText, MenuPageMain.instance.marketingMessageText, button })
        {
            if (!text)
                continue;

            var uv = new List<Vector4>();
            text.mesh?.GetUVs(0, uv);
            var canvas = text.canvas;
            Logger.LogDebug($"[MarketingPopup] {text.name} active={text.isActiveAndEnabled} chars={text.textInfo?.characterCount} " +
                            $"uv0.w={(uv.Count > 0 ? uv[0].w.ToString("G4") : "none")} lossyY={text.transform.lossyScale.y:G4} " +
                            $"canvas={canvas?.name} mode={canvas?.renderMode} channels={canvas?.additionalShaderChannels} " +
                            $"root={canvas?.rootCanvas.name} rootChannels={canvas?.rootCanvas.additionalShaderChannels} " +
                            $"material={text.fontSharedMaterial?.name} shader={text.fontSharedMaterial?.shader.name}");
        }
    }

    private void SetupControllers()
    {
        mainCamera.transform.parent.gameObject.AddComponent<XRRayInteractorManager>();
    }

    private static IEnumerator LobbyLinkCopy()
    {
        while (true)
        {
            yield return null;
            
            if ((!UnityEngine.Input.GetKey(KeyCode.LeftControl) && !UnityEngine.Input.GetKey(KeyCode.RightControl)) ||
                !UnityEngine.Input.GetKeyDown(KeyCode.C)) 
                continue;
            
            var lobby = SteamManager.instance.currentLobby;
            var link = $"steam://joinlobby/3241660/{lobby.Id}/{lobby.Owner.Id}";

            GUIUtility.systemCopyBuffer = link;
            
            Logger.LogInfo($"Copied lobby link: {link}");
        }
        
        // ReSharper disable once IteratorNeverReturns
    }
    
    private static void OnResetHeight(InputAction.CallbackContext obj)
    {
        VRCameraAim.instance.SetPlayerAim(0, true);
    }
}