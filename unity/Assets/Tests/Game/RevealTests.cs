// EditMode tests for M3 Reveal: the cooldown rules (plain class, the test supplies the clock), the
// scan ring's shape and animation curves, and the monster's silhouette renderers.
using NUnit.Framework;
using UnityEngine;

namespace ArMap.Game.Tests
{
    public class RevealCooldownTests
    {
        [Test]
        public void StartsReady_WithNothingRevealed()
        {
            var cooldown = new RevealCooldown(3f, 10f);
            Assert.AreEqual(3f, cooldown.RevealSeconds);
            Assert.AreEqual(10f, cooldown.CooldownSeconds);
            Assert.IsTrue(cooldown.IsReady(0f));
            Assert.IsTrue(cooldown.IsReady(-5f));
            Assert.IsFalse(cooldown.IsRevealActive(0f));
            Assert.AreEqual(0f, cooldown.CooldownRemaining(0f));
            Assert.AreEqual(0, cooldown.SecondsToShow(0f));
        }

        [Test]
        public void Activate_OpensTheRevealWindow_ForRevealSeconds()
        {
            var cooldown = new RevealCooldown(3f, 10f);
            Assert.IsTrue(cooldown.TryActivate(100f));
            Assert.IsTrue(cooldown.IsRevealActive(100f));
            Assert.IsTrue(cooldown.IsRevealActive(102.9f));
            Assert.IsFalse(cooldown.IsRevealActive(103f));
            Assert.IsFalse(cooldown.IsRevealActive(200f));
        }

        [Test]
        public void Activate_LocksTheAbility_ForCooldownSeconds_CountedFromThePress()
        {
            var cooldown = new RevealCooldown(3f, 10f);
            Assert.IsTrue(cooldown.TryActivate(100f));
            Assert.IsFalse(cooldown.IsReady(100f));
            Assert.IsFalse(cooldown.IsReady(109.9f));
            Assert.AreEqual(10f, cooldown.CooldownRemaining(100f), 1e-4f);
            Assert.AreEqual(4f, cooldown.CooldownRemaining(106f), 1e-4f);
            Assert.IsTrue(cooldown.IsReady(110f));
            Assert.AreEqual(0f, cooldown.CooldownRemaining(110f));
            Assert.AreEqual(0f, cooldown.CooldownRemaining(500f));
        }

        [Test]
        public void PressWhileLocked_IsRefused_AndChangesNothing()
        {
            var cooldown = new RevealCooldown(3f, 10f);
            Assert.IsTrue(cooldown.TryActivate(100f));
            Assert.IsFalse(cooldown.TryActivate(101f));
            Assert.IsFalse(cooldown.TryActivate(109.5f));
            // The refused presses neither extended the window nor the lock.
            Assert.IsFalse(cooldown.IsRevealActive(103f));
            Assert.IsTrue(cooldown.IsReady(110f));
        }

        [Test]
        public void AfterTheCooldown_ItCanBeUsedAgain()
        {
            var cooldown = new RevealCooldown(3f, 10f);
            Assert.IsTrue(cooldown.TryActivate(100f));
            Assert.IsTrue(cooldown.TryActivate(110f));
            Assert.IsTrue(cooldown.IsRevealActive(112f));
            Assert.IsFalse(cooldown.IsReady(119f));
            Assert.IsTrue(cooldown.IsReady(120f));
        }

        [Test]
        public void SecondsToShow_RoundsUp_AndNeverShowsZeroWhileLocked()
        {
            var cooldown = new RevealCooldown(3f, 10f);
            cooldown.TryActivate(100f);
            Assert.AreEqual(10, cooldown.SecondsToShow(100f));
            Assert.AreEqual(10, cooldown.SecondsToShow(100.5f));
            Assert.AreEqual(9, cooldown.SecondsToShow(101f));
            Assert.AreEqual(9, cooldown.SecondsToShow(101.2f));
            Assert.AreEqual(1, cooldown.SecondsToShow(109.2f));
            Assert.AreEqual(1, cooldown.SecondsToShow(109.9995f));
            Assert.AreEqual(0, cooldown.SecondsToShow(110f));
            Assert.AreEqual(0, cooldown.SecondsToShow(130f));
        }

        [Test]
        public void EndReveal_ClosesTheWindow_ButTheLockKeepsRunning()
        {
            var cooldown = new RevealCooldown(3f, 10f);
            cooldown.TryActivate(100f);
            cooldown.EndReveal();
            Assert.IsFalse(cooldown.IsRevealActive(100.5f));
            Assert.IsFalse(cooldown.IsReady(105f));
            Assert.IsFalse(cooldown.TryActivate(105f));
            Assert.AreEqual(5f, cooldown.CooldownRemaining(105f), 1e-4f);
            Assert.IsTrue(cooldown.IsReady(110f));
        }

        [Test]
        public void Reset_MakesItReadyAtOnce()
        {
            var cooldown = new RevealCooldown(3f, 10f);
            cooldown.TryActivate(100f);
            cooldown.Reset();
            Assert.IsFalse(cooldown.IsRevealActive(100.5f));
            Assert.IsTrue(cooldown.IsReady(100.5f));
            Assert.IsTrue(cooldown.TryActivate(100.5f));
        }

        [Test]
        public void BadDurations_BecomeZero()
        {
            foreach (float bad in new[] { 0f, -4f, float.NaN, float.PositiveInfinity, float.NegativeInfinity })
            {
                var cooldown = new RevealCooldown(bad, bad);
                Assert.AreEqual(0f, cooldown.RevealSeconds);
                Assert.AreEqual(0f, cooldown.CooldownSeconds);
                Assert.IsTrue(cooldown.TryActivate(5f));
                Assert.IsFalse(cooldown.IsRevealActive(5f));
                Assert.IsTrue(cooldown.IsReady(5f));
                Assert.AreEqual(0, cooldown.SecondsToShow(5f));
            }
        }

        [Test]
        public void CooldownShorterThanTheReveal_APressRestartsTheWindow()
        {
            var cooldown = new RevealCooldown(3f, 1f);
            Assert.IsTrue(cooldown.TryActivate(10f));
            Assert.IsFalse(cooldown.TryActivate(10.5f));
            Assert.IsTrue(cooldown.TryActivate(11f));
            Assert.IsTrue(cooldown.IsRevealActive(13.9f));
            Assert.IsFalse(cooldown.IsRevealActive(14f));
        }
    }

    public class ScanPulseTests
    {
        [Test]
        public void Ring_IsFlatOnTheGround_InsideTheUnitDisc_AndFadesAtBothEdges()
        {
            Mesh mesh = ScanPulseEffect.BuildRingMesh(24);
            try
            {
                Vector3[] vertices = mesh.vertices;
                Color32[] colors = mesh.colors32;
                Assert.AreEqual(72, vertices.Length);
                Assert.AreEqual(72, colors.Length);
                Assert.AreEqual(24 * 12, mesh.triangles.Length);
                for (int i = 0; i < vertices.Length; i++)
                {
                    Assert.AreEqual(0f, vertices[i].y);
                    float r = new Vector2(vertices[i].x, vertices[i].z).magnitude;
                    Assert.LessOrEqual(r, 1f + 1e-5f);
                    bool peak = Mathf.Abs(r - ScanPulseEffect.PeakRadius) < 1e-4f;
                    Assert.AreEqual(peak ? 255 : 0, colors[i].a, "alpha at radius " + r);
                }
                Assert.AreEqual(2f, mesh.bounds.size.x, 1e-3f);
                Assert.AreEqual(2f, mesh.bounds.size.z, 1e-3f);
            }
            finally
            {
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void Ring_TrianglesFaceUp()
        {
            Mesh mesh = ScanPulseEffect.BuildRingMesh(12);
            try
            {
                Vector3[] v = mesh.vertices;
                int[] t = mesh.triangles;
                for (int i = 0; i < t.Length; i += 3)
                {
                    Vector3 normal = Vector3.Cross(v[t[i + 1]] - v[t[i]], v[t[i + 2]] - v[t[i]]);
                    Assert.Greater(normal.y, 0f, "triangle " + i / 3);
                }
            }
            finally
            {
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void Radius_GrowsFromTheCentreToTheEdge_AndNeverShrinks()
        {
            Assert.AreEqual(0f, ScanPulseEffect.RadiusFraction(0f));
            Assert.AreEqual(1f, ScanPulseEffect.RadiusFraction(1f));
            Assert.AreEqual(0f, ScanPulseEffect.RadiusFraction(-1f));
            Assert.AreEqual(1f, ScanPulseEffect.RadiusFraction(3f));
            float last = 0f;
            for (int i = 1; i <= 20; i++)
            {
                float r = ScanPulseEffect.RadiusFraction(i / 20f);
                Assert.Greater(r, last);
                last = r;
            }
        }

        [Test]
        public void Strength_IsFullAtFirst_AndZeroAtTheEnd()
        {
            Assert.AreEqual(1f, ScanPulseEffect.Strength(0f));
            Assert.AreEqual(1f, ScanPulseEffect.Strength(0.5f));
            Assert.AreEqual(0.5f, ScanPulseEffect.Strength(0.8f), 1e-4f);
            Assert.AreEqual(0f, ScanPulseEffect.Strength(1f), 1e-5f);
            Assert.AreEqual(0f, ScanPulseEffect.Strength(2f), 1e-5f);
        }

        [Test]
        public void Effect_IsHiddenUntilPlayed_SizedInLocalMetres_AndStops()
        {
            var root = new GameObject("map root");
            try
            {
                var go = new GameObject("pulse");
                go.transform.SetParent(root.transform, false);
                var pulse = go.AddComponent<ScanPulseEffect>();
                pulse.Initialize(null);
                var renderer = go.GetComponent<MeshRenderer>();
                Assert.IsNotNull(renderer.sharedMaterial, "ArMap/ScanPulse shader must exist");
                Assert.AreEqual(ScanPulseEffect.ShaderName, renderer.sharedMaterial.shader.name);
                Assert.IsFalse(renderer.enabled);
                Assert.IsFalse(pulse.IsPlaying);

                pulse.Play(150f, 0.6f);
                Assert.IsTrue(pulse.IsPlaying);
                Assert.IsTrue(renderer.enabled);
                // It lies on the ground plane of the map frame: no rotation, scaled in x and z only.
                Assert.AreEqual(Quaternion.identity, go.transform.localRotation);
                Assert.AreEqual(1f, go.transform.localScale.y);
                Assert.AreEqual(go.transform.localScale.x, go.transform.localScale.z);
                Assert.LessOrEqual(go.transform.localScale.x, 150f);

                pulse.Stop();
                Assert.IsFalse(pulse.IsPlaying);
                Assert.IsFalse(renderer.enabled);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void ScanShader_DrawsInTheTransparentQueue()
        {
            Shader shader = Shader.Find(ScanPulseEffect.ShaderName);
            Assert.IsNotNull(shader);
            Assert.GreaterOrEqual(shader.renderQueue, (int)UnityEngine.Rendering.RenderQueue.Transparent);
        }
    }

    public class MonsterRevealTests
    {
        // Two legs, body, two arms, tail, head, two eyes.
        const int Parts = 9;

        static MonsterController Create(GameObject root, float maxHealth = 3f)
        {
            var go = new GameObject("Monster");
            go.transform.SetParent(root.transform, false);
            var monster = go.AddComponent<MonsterController>();
            monster.Initialize(new Vector3(10f, 0f, 10f), 15f, null, null, false, maxHealth);
            return monster;
        }

        static int EnabledSilhouettes(MonsterController monster)
        {
            int count = 0;
            foreach (MeshRenderer renderer in monster.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (renderer.sharedMaterial != null && renderer.sharedMaterial.shader.name == MonsterController.RevealShaderName
                    && renderer.enabled) count++;
            }
            return count;
        }

        [Test]
        public void NotRevealed_ThereIsNoSilhouette_AndNoExtraRenderers()
        {
            var root = new GameObject("map root");
            try
            {
                IMonster monster = Create(root);
                Assert.IsFalse(monster.IsRevealed);
                // The parts, nothing else: the silhouette costs nothing until it is first used.
                Assert.AreEqual(Parts, root.GetComponentsInChildren<MeshRenderer>(true).Length);
                monster.SetRevealed(false);
                Assert.AreEqual(Parts, root.GetComponentsInChildren<MeshRenderer>(true).Length);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void Revealed_EveryPartGetsOneSilhouette_SharingItsMesh()
        {
            var root = new GameObject("map root");
            try
            {
                MonsterController monster = Create(root);
                monster.SetRevealed(true);
                Assert.IsTrue(monster.IsRevealed);
                Assert.AreEqual(Parts, EnabledSilhouettes(monster));
                Assert.AreEqual(Parts * 2, root.GetComponentsInChildren<MeshRenderer>(true).Length);

                Material shared = null;
                foreach (MeshRenderer renderer in monster.GetComponentsInChildren<MeshRenderer>(true))
                {
                    if (renderer.sharedMaterial.shader.name != MonsterController.RevealShaderName) continue;
                    // One material for all of them, and the mesh of the part it hangs under.
                    if (shared == null) shared = renderer.sharedMaterial;
                    Assert.AreSame(shared, renderer.sharedMaterial);
                    Transform part = renderer.transform.parent;
                    Assert.AreSame(part.GetComponent<MeshFilter>().sharedMesh, renderer.GetComponent<MeshFilter>().sharedMesh);
                    Assert.AreEqual(Vector3.zero, renderer.transform.localPosition);
                    Assert.AreEqual(Vector3.one, renderer.transform.localScale);
                }
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void RevealOffAndOnAgain_ReusesTheSameRenderers()
        {
            var root = new GameObject("map root");
            try
            {
                MonsterController monster = Create(root);
                monster.SetRevealed(true);
                monster.SetRevealed(true);
                monster.SetRevealed(false);
                Assert.IsFalse(monster.IsRevealed);
                Assert.AreEqual(0, EnabledSilhouettes(monster));
                monster.SetRevealed(true);
                Assert.AreEqual(Parts, EnabledSilhouettes(monster));
                Assert.AreEqual(Parts * 2, root.GetComponentsInChildren<MeshRenderer>(true).Length);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void Reveal_DoesNotChangeTheTargetOrTheHealth()
        {
            var root = new GameObject("map root");
            try
            {
                IMonster monster = Create(root);
                Vector3 position = monster.LocalPosition;
                float height = monster.HeightMetres, radius = monster.RadiusMetres;
                monster.SetRevealed(true);
                Assert.AreEqual(position, monster.LocalPosition);
                Assert.AreEqual(height, monster.HeightMetres);
                Assert.AreEqual(radius, monster.RadiusMetres);
                Assert.AreEqual(monster.MaxHealth, monster.Health);
                Assert.IsTrue(monster.IsAlive);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void ADeadMonster_CannotBeRevealed()
        {
            var root = new GameObject("map root");
            try
            {
                MonsterController monster = Create(root, 1f);
                monster.ApplyDamage(1f);
                Assert.IsFalse(monster.IsAlive);
                monster.SetRevealed(true);
                Assert.IsFalse(monster.IsRevealed);
                Assert.AreEqual(Parts, root.GetComponentsInChildren<MeshRenderer>(true).Length);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void RemovingTheMonster_LeavesNothingBehind()
        {
            var root = new GameObject("map root");
            try
            {
                MonsterController monster = Create(root);
                monster.SetRevealed(true);
                Object.DestroyImmediate(monster.gameObject);
                Assert.AreEqual(0, root.transform.childCount);
                Assert.AreEqual(0, root.GetComponentsInChildren<MeshRenderer>(true).Length);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void GameShaders_CompileWithoutErrors()
        {
            foreach (string name in new[] { "ArMap/Flat", MonsterController.RevealShaderName, ScanPulseEffect.ShaderName })
            {
                Shader shader = Shader.Find(name);
                Assert.IsNotNull(shader, name);
                Assert.IsTrue(shader.isSupported, name + " is not supported");
                Assert.IsFalse(UnityEditor.ShaderUtil.ShaderHasError(shader), name + " has compile errors");
                Assert.AreEqual(0, UnityEditor.ShaderUtil.GetShaderMessageCount(shader), name + " has compile messages");
            }
        }

        [Test]
        public void SilhouetteShader_DrawsAfterTheMap_AndTheBodyMarksTheStencil()
        {
            Shader xray = Shader.Find(MonsterController.RevealShaderName);
            Assert.IsNotNull(xray);
            // After every opaque map surface (Geometry), before the transparent queue (labels).
            Assert.Greater(xray.renderQueue, (int)UnityEngine.Rendering.RenderQueue.Geometry);
            Assert.Less(xray.renderQueue, (int)UnityEngine.Rendering.RenderQueue.Transparent);

            var root = new GameObject("map root");
            try
            {
                MonsterController monster = Create(root);
                foreach (MeshRenderer renderer in monster.GetComponentsInChildren<MeshRenderer>(true))
                    Assert.AreEqual(1f, renderer.sharedMaterial.GetFloat("_StencilRef"), renderer.name);
                // The map's own surfaces write 0 unless told otherwise.
                var map = new Material(Shader.Find("ArMap/Flat"));
                Assert.AreEqual(0f, map.GetFloat("_StencilRef"));
                Object.DestroyImmediate(map);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }
    }
}
