using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace IndoorPet
{
    public sealed class SharkModel : MonoBehaviour
    {
        static readonly Color Blue = new Color32(101, 146, 207, 255);
        static readonly Color Cream = new Color32(238, 236, 219, 255);
        static readonly Color Ink = new Color32(38, 38, 38, 255);
        static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
        const float WaveSeconds = 1.2f;
        static readonly Vector2[] BodyProfile =
        {
            new Vector2(0, -1.52f), new Vector2(.12f, -1.424f), new Vector2(.25f, -1.216f),
            new Vector2(.44f, -.96f), new Vector2(.66f, -.656f), new Vector2(.84f, -.304f),
            new Vector2(.92f, .04f), new Vector2(.9f, .36f), new Vector2(.74f, .672f),
            new Vector2(.45f, .88f), new Vector2(0, .976f),
        };

        readonly List<Mesh> _meshes = new();
        readonly Transform[] _eyes = new Transform[2];
        readonly Transform[] _squints = new Transform[2];
        readonly Transform[] _pectoral = new Transform[2];
        Material _material;
        Transform _motion;
        Transform _torso;
        Transform _tail;
        Mood _mood;
        Reaction _reaction;
        float _reactionTime;
        float _time;
        float _swim;
        float _tailPhase;
        float _blinkAt = 1.5f;
        float _blinkTime = .16f;
        float _celebrateTime;
        float _waveTime = WaveSeconds;
        int _point;

        public Collider HitCollider { get; private set; }

        public void Build()
        {
            if (_motion != null) return;
            // The resource keeps URP Unlit in player builds that only create the shark at runtime.
            _material = Resources.Load<Material>("IndoorPetUnlit");
            _motion = Part(transform, "Swim motion");
            _torso = Part(_motion, "Torso");
            var body = Surface("Body", 42, 40, (t, angle) =>
            {
                var z = Mathf.Lerp(BodyProfile[0].y, BodyProfile[^1].y, t);
                var radius = Radius(z);
                return new Vector3(radius * Mathf.Cos(angle), .92f * radius * Mathf.Sin(angle), z);
            }, true);
            RenderPart(_torso, body, Blue, .06f, Cream);

            var dorsal = Part(_torso, "Dorsal");
            dorsal.localPosition = new Vector3(0, .61f, -.05f);
            Fin(dorsal, "Dorsal fin", .09f, new[]
            {
                new Vector2(0, .4f), new Vector2(.3f, .05f), new Vector2(.72f, -.3f),
                new Vector2(.3f, -.28f), new Vector2(0, -.42f),
                new Vector2(0, -.01f), new Vector2(0, .4f),
            });

            _tail = Part(_torso, "Tail pivot");
            _tail.localPosition = new Vector3(0, 0, -1.25f);
            var tail = Fin(_tail, "Tail fin", .09f, new[]
            {
                new Vector2(0, .06f), new Vector2(.24f, -.24f), new Vector2(.768f, -.624f),
                new Vector2(.192f, -.408f), new Vector2(0, -.48f),
                new Vector2(-.144f, -.396f), new Vector2(-.528f, -.528f),
                new Vector2(-.168f, -.216f), new Vector2(0, .06f),
            });
            tail.localPosition = new Vector3(0, 0, -.22f);

            BuildFace();
            for (var i = 0; i < 2; i++)
            {
                var side = i == 0 ? -1 : 1;
                var pivot = _pectoral[i] = Part(_torso, side < 0 ? "Left paddle" : "Right paddle");
                pivot.localPosition = Skin(new Vector3(side * .8f, -.5f, .25f), 0f);
                var fin = Oval(pivot, side < 0 ? "Left pectoral fin" : "Right pectoral fin",
                    new Vector3(.54f, .07f, .19f), Blue, .045f); // 1.6× the artifact's length
                fin.localPosition = new Vector3(side * .42f, 0, 0);
            }

            var capsule = _torso.gameObject.AddComponent<CapsuleCollider>();
            capsule.direction = 2;
            capsule.center = new Vector3(0, 0, -.22f);
            capsule.radius = .91f;
            capsule.height = 2.65f;
            capsule.isTrigger = true;
            HitCollider = capsule;
            Tick(0f);
        }

        void BuildFace()
        {
            var smile = new Vector3[19];
            Vector3 Grin(float t) => new Vector3(.72f * t, -.02f - .16f * (1f - t * t), .85f);
            for (var i = 0; i < smile.Length; i++)
                smile[i] = Skin(Grin(i / 9f - 1f), .013f);
            Stroke(_torso, "Smile", smile, .037f);

            for (var i = 0; i < 6; i++)
            {
                var t = (i - 2.5f) * .28f;
                var anchor = OnSkin("Tooth anchor", new Vector3(.72f * t, -.12f - .16f * (1f - t * t), .85f), -.04f);
                // Tip, rim, base centre: a capped three-sided cone, one edge facing out of the face.
                var cone = Surface($"Tooth {i + 1}", 2, 3, (k, angle) =>
                {
                    var radius = .11f * (k <= .5f ? k * 2f : 2f - k * 2f);
                    angle -= Mathf.PI * .5f;
                    return new Vector3(radius * Mathf.Cos(angle), radius * Mathf.Sin(angle), Mathf.Min(k * 2f, 1f) * .25f - .125f);
                });
                RenderPart(anchor, cone, Cream, .022f).localRotation = Quaternion.Euler(-90, 0, 0);
            }

            for (var i = 0; i < 2; i++)
            {
                var side = i == 0 ? -1 : 1;
                var label = side < 0 ? "Left" : "Right";
                var ray = new Vector3(.5f * side, .3f, .86f);
                var eye = _eyes[i] = OnSkin(label + " eye anchor", ray, .01f);
                Oval(eye, label + " eye", new Vector3(.1425f, .108f, .0675f), Ink);

                _squints[i] = Stroke(_torso, label + " squint", new[]
                {
                    Skin(ray + new Vector3(side * .10f, .11f, 0), .016f),
                    Skin(ray + new Vector3(-side * .08f, 0, 0), .016f),
                    Skin(ray + new Vector3(side * .10f, -.11f, 0), .016f),
                }, .031f);

                var nostril = OnSkin(label + " nostril anchor", new Vector3(side * .1f, .29f, 1f), .006f);
                Oval(nostril, label + " nostril", new Vector3(.029f, .022f, .014f), Ink);
                for (var gill = 0; gill < 3; gill++)
                {
                    var y = .16f - gill * .13f;
                    var z = .12f - gill * .12f;
                    Stroke(_torso, label + " gill", new[]
                    {
                        Skin(new Vector3(side * .9f, y, z), .012f),
                        Skin(new Vector3(side * .9f, y - .14f, z - .10f), .012f),
                    }, .022f);
                }
            }
        }

        public void SetMood(Mood mood)
        {
            if (_mood != mood && mood == Mood.Celebrate) _celebrateTime = 0f;
            _mood = mood;
        }

        public void React(Reaction reaction)
        {
            _reaction = reaction;
            _reactionTime = 0f;
            if (reaction == Reaction.Wiggle) _blinkTime = 0f;
        }

        public void SetSwim(float swim) => _swim = Mathf.Clamp01(swim);
        public void SetPoint(int side) => _point = Math.Sign(side);
        public void Wave() => _waveTime = 0f;

        public void Tick(float dt)
        {
            _time += dt;
            _tailPhase += dt * (7f + _swim * 5f);
            _tail.localRotation = Quaternion.Euler(0, Mathf.Sin(_tailPhase) * (19f + _swim * 12f), 0);
            _waveTime += dt;
            // The free fin waves, so a pointed turn stays readable.
            var waving = _waveTime < WaveSeconds ? (_point == 1 ? -1 : 1) : 0;
            for (var i = 0; i < 2; i++)
            {
                var side = i == 0 ? -1 : 1;
                var raised = _point == side;
                var flap = side == waving ? side * (50f + Mathf.Sin(_waveTime * 14f) * 20f)
                    : raised ? side * 40f + Mathf.Sin(_time * 11f) * 8f
                    : -side * 26f + Mathf.Sin(_time * 4f + side) * 7f;
                // Raised fins stay in the face plane; swept back they hide behind the body.
                var sweep = raised || side == waving ? 0f : side * 20f;
                var pivot = _pectoral[i];
                pivot.localRotation = Quaternion.Slerp(pivot.localRotation, Quaternion.Euler(0, sweep, flap), dt * 8f);
            }

            if (_time >= _blinkAt)
            {
                _blinkTime = 0f;
                _blinkAt = _time + UnityEngine.Random.Range(2.2f, 5.2f);
            }
            _blinkTime += dt;
            var eyeY = _blinkTime < .16f ? .1f + .9f * Mathf.Abs(1f - _blinkTime / .08f) : 1f;
            var shut = _mood is Mood.Happy or Mood.Celebrate;
            var roll = Mathf.Sin(_time * 3.1f) * 4f;
            var sway = Mathf.Sin(_time * 2.3f) * 6f;
            if (_mood == Mood.Worried)
            {
                roll += Mathf.Sin(_time * 1.3f) * 9f;
                sway += Mathf.Sin(_time * .9f) * 26f;
            }
            var y = Mathf.Sin(_time * 2.4f) * .09f;
            var scale = Vector3.one;
            var turn = 0f;

            if (_reaction != Reaction.None)
            {
                _reactionTime += dt;
                var duration = _reaction switch
                {
                    Reaction.Wiggle => .7f,
                    Reaction.Squash => .65f,
                    Reaction.Spin => .85f,
                    Reaction.Puff => 1.2f,
                    _ => 2.4f,
                };
                var k = Mathf.Clamp01(_reactionTime / duration);
                switch (_reaction)
                {
                    case Reaction.Wiggle:
                        roll += Mathf.Sin(_reactionTime * 42f) * 16f * (1f - k);
                        break;
                    case Reaction.Squash:
                        var wave = Mathf.Sin(k * Mathf.PI * 3f) * (1f - k);
                        scale = new Vector3(1f + .18f * wave, 1f - .26f * wave, 1f + .18f * wave);
                        shut = k < 1f;
                        break;
                    case Reaction.Spin:
                        turn = Mathf.SmoothStep(0f, 360f, k);
                        y += Mathf.Sin(k * Mathf.PI) * .45f;
                        break;
                    case Reaction.Puff:
                        scale *= 1f + .2f * Mathf.Clamp01(Mathf.Min(k, 1f - k) * 5f);
                        roll += Mathf.Sin(_reactionTime * 30f) * 3f * (1f - k);
                        shut = k < 1f;
                        break;
                    case Reaction.Flop:
                        var flop = Mathf.Clamp01(Mathf.Min(k * 4f, (1f - k) * 5f));
                        roll += 166f * flop;
                        eyeY = Mathf.Lerp(1f, .12f, flop);
                        y -= .2f * flop;
                        shut = false;
                        break;
                }
                if (k == 1f) _reaction = Reaction.None;
            }
            else if (_mood == Mood.Celebrate)
            {
                _celebrateTime += dt;
                var hop = Mathf.Clamp01(_celebrateTime % 2.2f / .9f);
                y += Mathf.Sin(hop * Mathf.PI) * .6f;
                turn = hop * 360f;
            }

            _motion.localPosition = Vector3.up * y;
            _motion.localScale = scale;
            _motion.localRotation = Quaternion.Euler(0, turn, roll);
            _torso.localRotation = Quaternion.Euler(-16f, sway, 0);
            for (var i = 0; i < 2; i++)
            {
                _eyes[i].gameObject.SetActive(!shut);
                _eyes[i].localScale = new Vector3(1, eyeY, 1);
                _squints[i].gameObject.SetActive(shut);
            }
        }

        static float Radius(float z)
        {
            if (z < BodyProfile[0].y || z > BodyProfile[^1].y) return 0;
            for (var i = 1; i < BodyProfile.Length; i++)
            {
                var a = BodyProfile[i - 1];
                var b = BodyProfile[i];
                if (z > b.y) continue;
                var t = Mathf.InverseLerp(a.y, b.y, z);
                if (i == 1) return b.x * Mathf.Sqrt(t);
                if (i == BodyProfile.Length - 1) return a.x * Mathf.Sqrt(1f - t);
                var start = (b.x - BodyProfile[i - 2].x) * .5f;
                var end = (BodyProfile[i + 1].x - a.x) * .5f;
                return a.x + t * (start + t * (3f * (b.x - a.x) - 2f * start - end
                    + t * (2f * (a.x - b.x) + start + end)));
            }
            return 0;
        }

        static Vector3 Skin(Vector3 ray, float lift)
        {
            ray.Normalize();
            var near = 0f;
            var far = 2f;
            for (var i = 0; i < 15; i++)
            {
                var t = (near + far) * .5f;
                var p = ray * t;
                var r = Radius(p.z);
                if (p.x * p.x + p.y * p.y / (.92f * .92f) < r * r) near = t;
                else far = t;
            }
            return ray * (near + lift);
        }

        Transform OnSkin(string name, Vector3 ray, float lift)
        {
            var part = Part(_torso, name);
            part.localPosition = Skin(ray, lift);
            var p = Skin(ray, 0f);
            var slope = (Radius(p.z + .001f) - Radius(p.z - .001f)) / .002f;
            part.localRotation = Quaternion.LookRotation(new Vector3(p.x, p.y / (.92f * .92f), -Radius(p.z) * slope));
            return part;
        }

        Transform Oval(Transform parent, string name, Vector3 size, Color color, float outline = 0f) =>
            RenderPart(parent, Surface(name, 12, 24, (t, angle) =>
            {
                var latitude = (t - .5f) * Mathf.PI;
                return new Vector3(size.x * Mathf.Cos(latitude) * Mathf.Cos(angle),
                    size.y * Mathf.Cos(latitude) * Mathf.Sin(angle), size.z * Mathf.Sin(latitude));
            }), color, outline);

        Transform Stroke(Transform parent, string name, Vector3[] line, float radius)
        {
            var mesh = Surface(name, line.Length - 1, 8, (t, angle) =>
            {
                var i = Mathf.RoundToInt(t * (line.Length - 1));
                var tangent = (line[Mathf.Min(i + 1, line.Length - 1)] - line[Mathf.Max(i - 1, 0)]).normalized;
                var across = Vector3.Cross(Vector3.forward, tangent).normalized;
                var up = Vector3.Cross(tangent, across);
                return line[i] + radius * (Mathf.Cos(angle) * across + Mathf.Sin(angle) * up);
            });
            return RenderPart(parent, mesh, Ink);
        }

        Transform Fin(Transform parent, string name, float thickness, Vector2[] curve,
            Color? color = null, float inkWidth = .032f)
        {
            const int steps = 8;
            var outline = new Vector2[(curve.Length - 1) / 2 * steps];
            var center = Vector2.zero;
            for (var i = 0; i < outline.Length; i++)
            {
                var start = i / steps * 2;
                var t = i % steps / (float)steps;
                outline[i] = Vector2.Lerp(Vector2.Lerp(curve[start], curve[start + 1], t),
                    Vector2.Lerp(curve[start + 1], curve[start + 2], t), t);
                center += outline[i] / outline.Length;
            }
            var area = 0f;
            for (var i = 0; i < outline.Length; i++)
            {
                var a = outline[i];
                var b = outline[(i + 1) % outline.Length];
                area += a.x * b.y - a.y * b.x;
            }
            if (area < 0f) Array.Reverse(outline);
            var mesh = Surface(name, 8, outline.Length, (t, angle) =>
            {
                var i = Mathf.RoundToInt(angle / (2f * Mathf.PI) * outline.Length) % outline.Length;
                var latitude = (t - .5f) * Mathf.PI;
                var point = Vector2.Lerp(center, outline[i], Mathf.Cos(latitude));
                return new Vector3(Mathf.Sin(latitude) * thickness, point.x, point.y);
            });
            return RenderPart(parent, mesh, color ?? Blue, inkWidth);
        }

        Mesh Surface(string name, int rings, int sides, Func<float, float, Vector3> vertex, bool belly = false)
        {
            var vertices = new Vector3[(rings + 1) * sides];
            var front = new List<int>();
            var cream = new List<int>();
            for (var ring = 0; ring <= rings; ring++)
            for (var side = 0; side < sides; side++)
            {
                var a = ring * sides + side;
                vertices[a] = vertex((float)ring / rings, side * 2f * Mathf.PI / sides);
                if (ring == rings) continue;
                var b = ring * sides + (side + 1) % sides;
                var lower = belly && side >= 25 && side < 35 && ring < rings - 3;
                var triangles = lower ? cream : front;
                triangles.Add(a);
                triangles.Add(b);
                triangles.Add(a + sides);
                triangles.Add(b);
                triangles.Add(b + sides);
                triangles.Add(a + sides);
            }
            var mesh = new Mesh { name = name, vertices = vertices, subMeshCount = belly ? 2 : 1 };
            mesh.SetTriangles(front, 0);
            if (belly) mesh.SetTriangles(cream, 1);
            mesh.RecalculateNormals();
            _meshes.Add(mesh);
            return mesh;
        }

        Transform RenderPart(Transform parent, Mesh mesh, Color color, float outline = 0f, Color? belly = null)
        {
            var part = Part(parent, mesh.name);
            part.gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = part.gameObject.AddComponent<MeshRenderer>();
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.sharedMaterials = belly.HasValue ? new[] { _material, _material } : new[] { _material };
            var tint = new MaterialPropertyBlock();
            tint.SetColor(BaseColor, color);
            renderer.SetPropertyBlock(tint, 0);
            if (belly.HasValue)
            {
                tint.SetColor(BaseColor, belly.Value);
                renderer.SetPropertyBlock(tint, 1);
            }
            if (outline > 0f)
            {
                var vertices = mesh.vertices;
                var normals = mesh.normals;
                for (var i = 0; i < vertices.Length; i++) vertices[i] += normals[i] * outline;
                var triangles = mesh.triangles;
                Array.Reverse(triangles);
                var hull = new Mesh { name = mesh.name + " outline", vertices = vertices, triangles = triangles };
                _meshes.Add(hull);
                RenderPart(part, hull, Ink);
            }
            return part;
        }

        static Transform Part(Transform parent, string name)
        {
            var part = new GameObject(name).transform;
            part.SetParent(parent, false);
            return part;
        }

        void OnDestroy()
        {
            foreach (var mesh in _meshes)
            {
                if (Application.isPlaying) Destroy(mesh);
                else DestroyImmediate(mesh);
            }
        }
    }
}
