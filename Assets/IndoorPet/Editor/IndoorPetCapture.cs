using System;
using System.IO;
using System.Reflection;
using IndoorAr.Editor.FlowScenarios;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace IndoorPet.Editor
{
    /// <summary>
    /// Pet proof PNGs in docs/pr-captures/&lt;folder&gt;/: shark-vs-ref.png (artifact sticker beside Unity renders)
    /// fins.png (the real buddy at a left turn, right turn, turn around and guidance-start wave),
    /// and ar-frame.png / ar-hold.png (the real buddy in a flow AR frame, route in view and off screen).
    /// Unity -batchmode -projectPath &lt;wt&gt; -executeMethod IndoorPet.Editor.IndoorPetCapture.Capture -quit
    /// [-petCaptureFolder 132] [-petRef &lt;ref-idle.png&gt;]. Needs graphics (no -nographics).
    /// </summary>
    public static class IndoorPetCapture
    {
        const int Tile = 512;

        public static void Capture()
        {
            try
            {
                var root = Path.GetDirectoryName(Application.dataPath);
                var folder = Path.Combine(root, "docs/pr-captures", Argument("-petCaptureFolder") ?? "132");
                Directory.CreateDirectory(folder);
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                SharkVersusReference(Path.Combine(folder, "shark-vs-ref.png"), Argument("-petRef"));
                Fins(Path.Combine(folder, "fins.png"));
                ArFrames(root, folder);
                EditorApplication.Exit(0);
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                EditorApplication.Exit(2);
            }
        }

        // Left: the artifact sticker. Middle: Unity shark in the sticker's 3/4 pose. Right: facing the visitor.
        static void SharkVersusReference(string file, string referencePath)
        {
            var image = new Texture2D(Tile * 3, Tile, TextureFormat.RGB24, false);
            var target = new RenderTexture(Tile, Tile, 24, RenderTextureFormat.ARGB32);
            var camera = new GameObject("Shark camera").AddComponent<Camera>();
            var shark = new GameObject("Swim Buddy").AddComponent<SharkModel>();
            try
            {
                if (referencePath != null && File.Exists(referencePath))
                {
                    var reference = new Texture2D(2, 2);
                    reference.LoadImage(File.ReadAllBytes(referencePath));
                    var pixels = reference.GetPixels(); // the sticker is transparent: put it on white like the renders
                    for (var i = 0; i < pixels.Length; i++) pixels[i] = Color.Lerp(Color.white, pixels[i], pixels[i].a);
                    reference.SetPixels(pixels);
                    reference.Apply();
                    Graphics.Blit(reference, target);
                    Read(target, image, 0);
                    Object.DestroyImmediate(reference);
                }
                shark.Build();
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.white;
                camera.fieldOfView = 30f;
                camera.targetTexture = target;
                camera.transform.SetPositionAndRotation(new Vector3(0f, .1f, 8f), Quaternion.LookRotation(Vector3.back));
                foreach (var (yaw, x) in new[] { (55f, Tile), (0f, Tile * 2) })
                {
                    shark.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
                    camera.Render();
                    Read(target, image, x);
                }
                File.WriteAllBytes(file, image.EncodeToPNG());
                Debug.Log($"[PetCapture] {file}");
            }
            finally
            {
                Object.DestroyImmediate(shark.gameObject);
                Object.DestroyImmediate(camera.gameObject);
                Object.DestroyImmediate(target);
                Object.DestroyImmediate(image);
            }
        }

        // Left to right: turn left, turn right, turn around, guidance-start wave at the top of its swing. Each tile is a fresh buddy
        // driven through the HUD's Shown event, rendered at batchmode Screen size so the hold spot matches.
        static void Fins(string file)
        {
            var (width, height) = (Screen.width, Screen.height);
            var shots = new (string Title, float RouteYaw, float Seconds)[]
            {
                ("Turn left", -30f, 1.5f), ("Turn right", 30f, 1.5f), ("Turn around", 160f, 1.5f), ("Go straight", 0f, .11f),
            };
            var image = new Texture2D(width * shots.Length, height, TextureFormat.RGB24, false);
            var target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
            var frame = typeof(IndoorPetBuddy).GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic);
            var hide = typeof(IndoorPetBuddy).GetMethod("SetVisible", BindingFlags.Instance | BindingFlags.NonPublic);
            for (var i = 0; i < shots.Length; i++)
            {
                var camera = new GameObject("AR camera").AddComponent<Camera>();
                var hud = new GameObject("HUD").AddComponent<IndoorAr.IndoorHud>();
                var pet = new GameObject("Indoor Pet").AddComponent<IndoorPetBuddy>();
                try
                {
                    camera.clearFlags = CameraClearFlags.SolidColor;
                    camera.backgroundColor = Color.white;
                    hud.Initialize(camera);
                    frame.Invoke(pet, null); // attaches to the HUD
                    hud.Show(new IndoorAr.IndoorHudView { State = IndoorAr.IndoorHudState.Scanning });
                    frame.Invoke(pet, null);
                    hud.Show(new IndoorAr.IndoorHudView
                    {
                        State = IndoorAr.IndoorHudState.Straight, Title = shots[i].Title, ArrowYaw = shots[i].RouteYaw, DistanceM = 9,
                    });
                    hide.Invoke(pet, new object[] { false }); // snap to the settled pose, e.g. the finished turn around
                    frame.Invoke(pet, null); // guidance starts: the shark waves
                    pet.GetComponentInChildren<SharkModel>().Tick(shots[i].Seconds);
                    var bubble = pet.GetComponentInChildren<Canvas>(true);
                    bubble.renderMode = RenderMode.ScreenSpaceCamera;
                    bubble.worldCamera = camera;
                    bubble.planeDistance = .29f;
                    camera.targetTexture = target;
                    camera.Render();
                    var previous = RenderTexture.active;
                    RenderTexture.active = target;
                    image.ReadPixels(new Rect(0, 0, width, height), width * i, 0);
                    RenderTexture.active = previous;
                }
                finally
                {
                    camera.targetTexture = null;
                    Object.DestroyImmediate(pet.gameObject);
                    Object.DestroyImmediate(hud.gameObject);
                    Object.DestroyImmediate(camera.gameObject);
                }
            }
            image.Apply();
            File.WriteAllBytes(file, image.EncodeToPNG());
            Object.DestroyImmediate(target);
            Object.DestroyImmediate(image);
            Debug.Log($"[PetCapture] {file}");
        }

        static void Read(RenderTexture target, Texture2D image, int x)
        {
            var previous = RenderTexture.active;
            RenderTexture.active = target;
            image.ReadPixels(new Rect(0, 0, Tile, Tile), x, 0);
            image.Apply();
            RenderTexture.active = previous;
        }

        // S17's same-floor walk with the real buddy attached to the runner's HUD.
        static void ArFrames(string root, string folder)
        {
            var scenario = FlowRegistry.All().Find(s => s.Id == "S17");
            using var driver = new FlowDriver(scenario, root);
            driver.Begin(new FlowStart { Door = "VEC119", Near = "VECelev1", Offset = new Vector3(3f, 0f, 0f) });
            driver.Walk(1f, false);
            var pet = new GameObject("Indoor Pet").AddComponent<IndoorPetBuddy>();
            var frame = typeof(IndoorPetBuddy).GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic);
            var hide = typeof(IndoorPetBuddy).GetMethod("SetVisible", BindingFlags.Instance | BindingFlags.NonPublic);

            void Shot(string name)
            {
                // Batchmode Screen is 640x480; place against it as a phone places against its screen, then render portrait.
                var texture = driver.Camera.targetTexture;
                driver.Camera.targetTexture = null;
                hide.Invoke(pet, new object[] { false }); // snap to this frame's pose
                frame.Invoke(pet, null);
                driver.Update();
                frame.Invoke(pet, null);
                driver.Camera.targetTexture = texture;
                // The bubble overlay draws only on screen; render it into the AR camera like the HUD.
                var bubble = pet.GetComponentInChildren<Canvas>(true);
                bubble.renderMode = RenderMode.ScreenSpaceCamera;
                bubble.worldCamera = driver.Camera;
                bubble.planeDistance = .29f;
                var written = driver.Capture("pet-" + name, true);
                bubble.renderMode = RenderMode.ScreenSpaceOverlay;
                var source = Path.Combine(root, written);
                var file = Path.Combine(folder, name + ".png");
                File.Copy(source, file, true);
                File.Delete(source);
                Debug.Log($"[PetCapture] {file}");
            }

            Shot("ar-frame");
            driver.Camera.transform.Rotate(0f, 180f, 0f, Space.World); // route behind: held lower-middle
            Shot("ar-hold");
        }

        static string Argument(string name)
        {
            var args = Environment.GetCommandLineArgs();
            var at = Array.IndexOf(args, name);
            return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
        }
    }
}
