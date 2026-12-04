using System;
using System.IO;
using IndoorAr;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace IndoorPet.Editor
{
    // Proof for the steady bubble: distance ticks 60 → 10 ft, then one instruction change.
    public static class PetBubbleCapture
    {
        const int Width = 720;
        const int Height = 1280;

        public static void Capture()
        {
            var folder = Environment.GetEnvironmentVariable("NAVIPET_PET_SHOTS");
            if (string.IsNullOrEmpty(folder)) throw new Exception("NAVIPET_PET_SHOTS is required");
            Directory.CreateDirectory(folder);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var camera = new GameObject("Preview camera").AddComponent<Camera>();
            camera.transform.position = new Vector3(0, 1.6f, -1); camera.transform.rotation = Quaternion.Euler(10, 0, 0);
            camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.36f, .42f, .47f);
            camera.fieldOfView = 60; camera.targetTexture = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32);
            var light = new GameObject("Light").AddComponent<Light>(); light.type = LightType.Directional; light.transform.rotation = Quaternion.Euler(45, -30, 0);
            Box("Floor", new Vector3(0, -.12f, 6), new Vector3(5, .2f, 16), new Color(.49f, .53f, .55f));
            Box("Left wall", new Vector3(-2.5f, 1.5f, 6), new Vector3(.2f, 3, 16), new Color(.70f, .74f, .76f));
            Box("Right wall", new Vector3(2.5f, 1.5f, 6), new Vector3(.2f, 3, 16), new Color(.65f, .70f, .73f));

            // The HUD as the pet leaves it: arrow and bottom title/detail hidden.
            var hud = new GameObject("HUD").AddComponent<IndoorHud>();
            hud.Initialize(camera);
            CameraSpace(hud.GetComponentInChildren<Canvas>(), camera, .5f);
            var view = MockIndoorRoute.Snapshot(IndoorHudPreview.DirectionToRoom, 1);
            hud.Show(view);
            hud.ArrowHidden = hud.DetailHidden = true;

            var shark = new GameObject("Swim Buddy").AddComponent<SharkModel>();
            shark.Build();
            shark.transform.position = camera.ViewportToWorldPoint(new Vector3(.5f, .42f, 2.4f)); // IndoorPetBuddy HoldDepth
            shark.transform.localScale = Vector3.one * .24f; // IndoorPetBuddy WorldScale
            var toCamera = camera.transform.position - shark.transform.position; toCamera.y = 0f;
            shark.transform.rotation = Quaternion.LookRotation(toCamera);

            var bubble = new GameObject("Pet bubble").AddComponent<PetBubble>();
            bubble.Build(_ => { });
            CameraSpace(bubble.GetComponentInChildren<Canvas>(), camera, .45f);

            var left = new PetOutput { BubbleTitle = "Turn left", BubbleLine = "Look this way to pick up the path" };
            var right = new PetOutput { BubbleTitle = "Turn right", BubbleLine = "Look this way to pick up the path" };
            var shots = new (PetOutput Output, string Distance, float Dt)[17];
            for (var i = 0; i < 11; i++) shots[i] = (left, (60 - i * 5) + " ft", 1f);
            var popDt = new[] { 0f, .07f, .07f, .14f, 1f, 1f };
            for (var i = 0; i < popDt.Length; i++) shots[11 + i] = (right, "10 ft", popDt[i]);

            int index = 0, pass = 0;
            EditorApplication.CallbackFunction update = null;
            update = () =>
            {
                try
                {
                    var shot = shots[index];
                    if (pass == 0)
                    {
                        bubble.Bind(shot.Output, shot.Distance);
                        var head = camera.WorldToScreenPoint(shark.transform.position + Vector3.up * (shark.transform.localScale.x * 1.65f));
                        bubble.Place(new Rect(0, 0, Width, Height), new Vector2(Width, Height), head, 196f, shot.Dt);
                    }
                    Canvas.ForceUpdateCanvases();
                    camera.Render();
                    if (++pass < 4) { EditorApplication.QueuePlayerLoopUpdate(); return; }
                    pass = 0;
                    RenderTexture.active = camera.targetTexture;
                    var image = new Texture2D(Width, Height, TextureFormat.RGB24, false);
                    image.ReadPixels(new Rect(0, 0, Width, Height), 0, 0); image.Apply();
                    File.WriteAllBytes(Path.Combine(folder, "frame-" + index.ToString("00") + ".png"), image.EncodeToPNG());
                    UnityEngine.Object.DestroyImmediate(image);
                    if (++index < shots.Length) { EditorApplication.QueuePlayerLoopUpdate(); return; }
                    EditorApplication.update -= update;
                    RenderTexture.active = null; camera.targetTexture.Release();
                    Debug.Log("[PetBubble] frames saved to " + folder);
                    EditorApplication.Exit(0);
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

        // An overlay canvas is not drawn into the render texture.
        static void CameraSpace(Canvas canvas, Camera camera, float distance)
        {
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = camera;
            canvas.planeDistance = distance;
            Canvas.ForceUpdateCanvases();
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
