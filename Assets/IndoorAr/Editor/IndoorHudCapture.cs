using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace IndoorAr.Editor
{
    public static class IndoorHudCapture
    {
        [MenuItem("Indoor AR/Open Mock HUD Preview")]
        public static void OpenPreview()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var camera = new GameObject("Preview camera").AddComponent<Camera>();
            camera.transform.position = new Vector3(0, 1.6f, -1); camera.transform.rotation = Quaternion.Euler(10, 0, 0);
            camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.36f, .42f, .47f);
            var light = new GameObject("Light").AddComponent<Light>(); light.type = LightType.Directional; light.transform.rotation = Quaternion.Euler(45, -30, 0);
            Box("Floor", new Vector3(0, -.12f, 6), new Vector3(5, .2f, 16), new Color(.49f, .53f, .55f));
            Box("Left wall", new Vector3(-2.5f, 1.5f, 6), new Vector3(.2f, 3, 16), new Color(.70f, .74f, .76f));
            Box("Right wall", new Vector3(2.5f, 1.5f, 6), new Vector3(.2f, 3, 16), new Color(.65f, .70f, .73f));
            var preview = new GameObject("Mock HUD preview").AddComponent<IndoorHudMockPreview>(); preview.previewCamera = camera;
            preview.pin = Pin(camera);
            Selection.activeGameObject = preview.gameObject;
        }

        public static void CaptureRoutes() => IndoorRouteCapture.Capture();

        public static void CaptureRouteGallery() => IndoorRouteGallery.Capture();

        // Batch-render a deliberately illustrative corridor and each agreed HUD state.
        public static void Capture()
        {
            var folder = Environment.GetEnvironmentVariable("NAVIPET_HUD_SHOTS");
            if (string.IsNullOrEmpty(folder)) throw new Exception("NAVIPET_HUD_SHOTS is required");
            Directory.CreateDirectory(folder);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var camera = new GameObject("Preview camera").AddComponent<Camera>();
            camera.transform.position = new Vector3(0, 1.6f, -1); camera.transform.rotation = Quaternion.Euler(10, 0, 0);
            camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.36f, .42f, .47f);
            camera.fieldOfView = 60; camera.targetTexture = new RenderTexture(720, 1280, 24, RenderTextureFormat.ARGB32);
            var light = new GameObject("Light").AddComponent<Light>(); light.type = LightType.Directional; light.transform.rotation = Quaternion.Euler(45, -30, 0); light.intensity = 1.2f;
            Box("Floor", new Vector3(0, -.12f, 6), new Vector3(5, .2f, 16), new Color(.49f, .53f, .55f));
            Box("Left wall", new Vector3(-2.5f, 1.5f, 6), new Vector3(.2f, 3, 16), new Color(.70f, .74f, .76f));
            Box("Right wall", new Vector3(2.5f, 1.5f, 6), new Vector3(.2f, 3, 16), new Color(.65f, .70f, .73f));
            Box("Ceiling", new Vector3(0, 3, 6), new Vector3(5, .15f, 16), new Color(.75f, .79f, .80f));
            for (int i = 0; i < 4; i++)
            {
                Box("Door", new Vector3(2.38f, 1, 1 + i * 3), new Vector3(.06f, 2, 1.2f), new Color(.29f, .36f, .41f));
                Box("Ceiling light", new Vector3(0, 2.9f, 1 + i * 3), new Vector3(1.2f, .04f, .35f), Color.white);
            }
            var pin = Pin(camera);
            var motion = pin.GetComponent<IndoorPinMotion>();
            var states = (IndoorHudPreview[])Enum.GetValues(typeof(IndoorHudPreview));
            const int pinFrames = 24;
            var framesFolder = Path.Combine(folder, "pin-frames");
            var webpPath = Path.Combine(folder, "destination-pin.webp");
            int index = 0, frames = 0;
            bool animating = false;
            IndoorHud hud = null;
            IndoorRoutePath path = null;
            // Floor top is y = -.02: the corridor box. The route walks down the hallway to the pin.
            var start = new Vector3(0f, -.02f, -.5f);
            var end = new Vector3(pin.position.x, start.y, pin.position.z);
            EditorApplication.CallbackFunction update = null;
            update = () =>
            {
                try
                {
                    var state = animating ? IndoorHudPreview.DirectionToRoom : states[index];
                    if (hud == null)
                    {
                        hud = new GameObject("HUD").AddComponent<IndoorHud>();
                        hud.Initialize(camera);
                        // An overlay canvas is not drawn into the render texture.
                        var canvas = hud.GetComponentInChildren<Canvas>();
                        canvas.renderMode = RenderMode.ScreenSpaceCamera;
                        canvas.planeDistance = .5f;
                        Canvas.ForceUpdateCanvases();
                        var view = MockIndoorRoute.Snapshot(state, 1, IndoorArRunner.PinLabelAnchor(pin));
                        view.WorldPin = pin;
                        // Only the route state draws the floor path, as on the phone.
                        if (state == IndoorHudPreview.DirectionToRoom)
                        {
                            path = new IndoorRoutePath(null);
                            view.FollowingRoute = true;
                            view.DistanceM = Vector3.Distance(start, end);
                            IndoorHudText.Apply(view);
                            path.Place(start, end);
                        }
                        hud.Show(view, path);
                    }
                    Canvas.ForceUpdateCanvases();
                    if (animating) motion.Apply(index * IndoorPinMotion.PeriodSeconds / pinFrames);
                    camera.Render();
                    if (++frames < 4) { EditorApplication.QueuePlayerLoopUpdate(); return; }
                    RenderTexture.active = camera.targetTexture;
                    var image = new Texture2D(720, 1280, TextureFormat.RGB24, false);
                    image.ReadPixels(new Rect(0, 0, 720, 1280), 0, 0); image.Apply();
                    var file = animating
                        ? Path.Combine(framesFolder, "pin-" + index.ToString("000") + ".png")
                        : Path.Combine(folder, state.ToString().ToLowerInvariant() + ".png");
                    File.WriteAllBytes(file, image.EncodeToPNG());
                    UnityEngine.Object.DestroyImmediate(image);
                    frames = 0;
                    if (animating)
                    {
                        if (++index < pinFrames) { EditorApplication.QueuePlayerLoopUpdate(); return; }
                        motion.Apply(0f);
                        EncodeWebp(framesFolder, pinFrames, webpPath);
                        Directory.Delete(framesFolder, true);
                        UnityEngine.Object.DestroyImmediate(hud.gameObject);
                        path?.Dispose(); path = null; hud = null;
                        EditorApplication.update -= update;
                        RenderTexture.active = null; camera.targetTexture.Release();
                        Debug.Log("[IndoorHud] screenshots and pin WebP saved to " + folder);
                        EditorApplication.Exit(0);
                        return;
                    }
                    UnityEngine.Object.DestroyImmediate(hud.gameObject);
                    path?.Dispose(); path = null;
                    hud = null;
                    if (++index < states.Length) { EditorApplication.QueuePlayerLoopUpdate(); return; }
                    index = 0;
                    animating = true;
                    Directory.CreateDirectory(framesFolder);
                    EditorApplication.QueuePlayerLoopUpdate();
                }
                catch (Exception error)
                {
                    EditorApplication.update -= update;
                    Debug.LogException(error);
                    EditorApplication.Exit(1);
                }
            };
            EditorApplication.update += update;
            EditorApplication.QueuePlayerLoopUpdate();
        }

        // A looping WebP of the pin over one animation period, built with WebP's own encoder.
        static void EncodeWebp(string framesFolder, int frameCount, string output)
        {
            var encoder = File.Exists("/opt/homebrew/bin/img2webp") ? "/opt/homebrew/bin/img2webp" : "img2webp";
            var arguments = "-loop 0 -d 42 -lossy -q 75 -m 6 -o \"" + output + "\"";
            for (var i = 0; i < frameCount; i++)
                arguments += " \"" + Path.Combine(framesFolder, "pin-" + i.ToString("000") + ".png") + "\"";
            var start = new System.Diagnostics.ProcessStartInfo
            {
                FileName = encoder,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };
            using var process = System.Diagnostics.Process.Start(start);
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0)
                throw new Exception("img2webp failed (" + process.ExitCode + "): " + error);
        }

        // The runner's own pin, core turned to the camera as on the phone.
        static Transform Pin(Camera camera)
        {
            var pin = IndoorArRunner.CreatePin(null, out _, out _);
            pin.position = new Vector3(1.3f, 1f, 4.5f);
            var away = pin.position - camera.transform.position; away.y = 0f;
            pin.rotation = Quaternion.LookRotation(away);
            return pin;
        }
        static void Box(string name, Vector3 position, Vector3 scale, Color color)
        {
            var box = GameObject.CreatePrimitive(PrimitiveType.Cube); box.name = name;
            box.transform.position = position; box.transform.localScale = scale;
            var material = new Material(Shader.Find("Universal Render Pipeline/Lit")); material.color = color;
            box.GetComponent<Renderer>().sharedMaterial = material;
        }
    }
}
