// EditMode tests for M5 (a round of several monsters): the round rules, the choice of the monster a
// select reaches, the placing of a round's monsters, the burst motion, the generated sounds and the
// HUD view. Map-root local frame throughout: metres, x east, y up, z north; Vector2 is (x, z).
using System;
using System.Collections.Generic;
using ArMap.Mappls;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using UnityEngine.UI;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace ArMap.Game.Tests
{
    public class MonsterRoundTests
    {
        [Test]
        public void NewRound_IsIdle_UntilItBegins()
        {
            var round = new MonsterRound();
            Assert.AreEqual(RoundPhase.Idle, round.Phase);
            Assert.IsFalse(round.IsRunning);
            Assert.AreEqual(0, round.Total);
            Assert.AreEqual(0, round.Left);
            Assert.IsFalse(round.HasBest);

            round.Begin(3);
            Assert.AreEqual(RoundPhase.Running, round.Phase);
            Assert.AreEqual(3, round.Total);
            Assert.AreEqual(3, round.Left);
            Assert.AreEqual(0, round.Killed);
            Assert.AreEqual(0f, round.ElapsedSeconds);
        }

        [Test]
        public void BeginWithNoMonsters_StartsNothing()
        {
            var round = new MonsterRound();
            round.Begin(0);
            Assert.AreEqual(RoundPhase.Idle, round.Phase);
            round.Begin(-2);
            Assert.AreEqual(RoundPhase.Idle, round.Phase);
            Assert.AreEqual(0, round.Total);
            round.Tick(5f);
            Assert.AreEqual(0f, round.ElapsedSeconds);
            Assert.IsFalse(round.RegisterKill());
        }

        [Test]
        public void KillsCountDown_AndOnlyTheLastOneWins()
        {
            var round = new MonsterRound();
            round.Begin(3);
            Assert.IsFalse(round.RegisterKill());
            Assert.AreEqual(2, round.Left);
            Assert.AreEqual(RoundPhase.Running, round.Phase);
            Assert.IsFalse(round.RegisterKill());
            Assert.AreEqual(1, round.Left);
            Assert.IsTrue(round.RegisterKill());
            Assert.AreEqual(0, round.Left);
            Assert.AreEqual(3, round.Killed);
            Assert.AreEqual(RoundPhase.Won, round.Phase);

            // Nothing more to kill: no second win, no negative count.
            Assert.IsFalse(round.RegisterKill());
            Assert.AreEqual(0, round.Left);
            Assert.AreEqual(3, round.Killed);
        }

        [Test]
        public void OneMonsterRound_IsWonByItsOnlyKill()
        {
            var round = new MonsterRound();
            round.Begin(1);
            Assert.IsTrue(round.RegisterKill());
            Assert.AreEqual(RoundPhase.Won, round.Phase);
        }

        [Test]
        public void Timer_RunsWhileRunning_AndFreezesAtTheWin()
        {
            var round = new MonsterRound();
            round.Tick(4f);
            Assert.AreEqual(0f, round.ElapsedSeconds, "idle keeps no time");

            round.Begin(2);
            round.Tick(1.5f);
            round.Tick(0f);
            round.Tick(-3f);
            round.Tick(float.NaN);
            round.Tick(2f);
            Assert.AreEqual(3.5f, round.ElapsedSeconds, 1e-5f);

            round.RegisterKill();
            round.Tick(10f);
            Assert.AreEqual(13.5f, round.ElapsedSeconds, 1e-5f, "a kill does not stop the clock");
            round.RegisterKill();
            round.Tick(60f);
            Assert.AreEqual(13.5f, round.ElapsedSeconds, 1e-5f, "the winning time stays");
        }

        [Test]
        public void BestTime_IsTheFastestWinOfTheSession()
        {
            var round = new MonsterRound();
            Win(round, 3, 40f);
            Assert.IsTrue(round.HasBest);
            Assert.IsTrue(round.LastWinWasBest, "the first win is the best so far");
            Assert.AreEqual(40f, round.BestSeconds, 1e-4f);

            Win(round, 3, 55f);
            Assert.IsFalse(round.LastWinWasBest);
            Assert.AreEqual(40f, round.BestSeconds, 1e-4f);
            Assert.AreEqual(55f, round.ElapsedSeconds, 1e-4f);

            Win(round, 3, 31f);
            Assert.IsTrue(round.LastWinWasBest);
            Assert.AreEqual(31f, round.BestSeconds, 1e-4f);
        }

        [Test]
        public void PlayAgain_StartsAFreshRound_AndKeepsTheBestTime()
        {
            var round = new MonsterRound();
            Win(round, 3, 20f);
            round.Begin(3); // Play again
            Assert.AreEqual(RoundPhase.Running, round.Phase);
            Assert.AreEqual(3, round.Left);
            Assert.AreEqual(0, round.Killed);
            Assert.AreEqual(0f, round.ElapsedSeconds);
            Assert.IsFalse(round.LastWinWasBest);
            Assert.IsTrue(round.HasBest);
            Assert.AreEqual(20f, round.BestSeconds, 1e-4f);
            round.Tick(2f);
            Assert.AreEqual(2f, round.ElapsedSeconds, 1e-5f);
        }

        [Test]
        public void PlayAgain_MayChangeTheNumberOfMonsters()
        {
            var round = new MonsterRound();
            Win(round, 3, 20f);
            round.Begin(5);
            Assert.AreEqual(5, round.Total);
            Assert.AreEqual(5, round.Left);
        }

        [Test]
        public void Reset_EndsTheRound_ButNotTheSessionsBestTime()
        {
            var round = new MonsterRound();
            Win(round, 2, 12f);
            round.Begin(3);
            round.Tick(7f);
            round.RegisterKill();

            round.Reset();
            Assert.AreEqual(RoundPhase.Idle, round.Phase);
            Assert.AreEqual(0, round.Total);
            Assert.AreEqual(0, round.Left);
            Assert.AreEqual(0, round.Killed);
            Assert.AreEqual(0f, round.ElapsedSeconds);
            Assert.IsTrue(round.HasBest);
            Assert.AreEqual(12f, round.BestSeconds, 1e-4f);

            // A kill reported late (a death effect still playing) and time change nothing.
            Assert.IsFalse(round.RegisterKill());
            round.Tick(3f);
            Assert.AreEqual(RoundPhase.Idle, round.Phase);
            Assert.AreEqual(0f, round.ElapsedSeconds);

            // Placing the map again starts from zero.
            round.Begin(3);
            Assert.AreEqual(3, round.Left);
            Assert.AreEqual(0f, round.ElapsedSeconds);
        }

        [Test]
        public void Reset_FromTheWinScreen_GoesIdle()
        {
            var round = new MonsterRound();
            Win(round, 3, 9f);
            round.Reset();
            Assert.AreEqual(RoundPhase.Idle, round.Phase);
            Assert.IsFalse(round.LastWinWasBest);
        }

        [Test]
        public void AreaChange_LeavesCountAndTimerAlone()
        {
            // An area change is not an event of the round: the controller re-hides or re-places
            // the monsters and never calls Begin or Reset. What is left and the clock carry on.
            var round = new MonsterRound();
            round.Begin(3);
            round.Tick(11f);
            round.RegisterKill();
            // ... area changes here ...
            round.Tick(4f);
            Assert.AreEqual(RoundPhase.Running, round.Phase);
            Assert.AreEqual(2, round.Left);
            Assert.AreEqual(3, round.Total);
            Assert.AreEqual(15f, round.ElapsedSeconds, 1e-4f);
            round.RegisterKill();
            Assert.IsTrue(round.RegisterKill());
            Assert.AreEqual(15f, round.BestSeconds, 1e-4f);
        }

        [Test]
        public void Clock_IsMinutesAndTwoDigitSeconds()
        {
            Assert.AreEqual("0:00", MonsterRound.FormatTime(0f));
            Assert.AreEqual("0:07", MonsterRound.FormatTime(7.99f));
            Assert.AreEqual("0:59", MonsterRound.FormatTime(59.9f));
            Assert.AreEqual("1:00", MonsterRound.FormatTime(60f));
            Assert.AreEqual("1:05", MonsterRound.FormatTime(65.2f));
            Assert.AreEqual("12:34", MonsterRound.FormatTime(754));
            Assert.AreEqual("0:00", MonsterRound.FormatTime(-4f));
            Assert.AreEqual("0:00", MonsterRound.FormatTime(float.NaN));
            Assert.AreEqual(0, MonsterRound.WholeSeconds(0.99f));
            Assert.AreEqual(1, MonsterRound.WholeSeconds(1f));
        }

        [Test]
        public void Texts()
        {
            Assert.AreEqual("Monsters left: 2 / 3   0:42", MonsterRound.HudText(2, 3, 42));
            Assert.AreEqual("City saved!", MonsterRound.WinTitle);
            Assert.AreEqual("Time 1:05\nBest 0:48", MonsterRound.WinBody(65f, 48f, false));
            Assert.AreEqual("Time 0:48\nNew best time!", MonsterRound.WinBody(48f, 48f, true));
            Assert.AreEqual("Got one! 2 monsters to go", MonsterRound.KillText(2));
            Assert.AreEqual("Got one! 1 monster to go", MonsterRound.KillText(1));
        }

        static void Win(MonsterRound round, int monsters, float seconds)
        {
            round.Begin(monsters);
            round.Tick(seconds);
            for (int i = 0; i < monsters; i++) round.RegisterKill();
            Assert.AreEqual(RoundPhase.Won, round.Phase);
        }
    }

    /// <summary>A monster that is only its target bound: enough for the hit test.</summary>
    sealed class FakeMonster : IMonster
    {
        public FakeMonster(float x, float z, float height = 15f, float radius = 4.2f)
        {
            LocalPosition = new Vector3(x, 0f, z);
            HeightMetres = height;
            RadiusMetres = radius;
        }

        public Vector3 LocalPosition { get; set; }
        public float HeightMetres { get; set; }
        public float RadiusMetres { get; set; }
        public float Health { get; set; } = 3f;
        public float MaxHealth => 3f;
        public bool IsAlive => Health > 0f;
        public Transform Transform => null;
        public bool IsRevealed { get; private set; }
        public float Emerged => 1f;
        public void SetRevealed(bool revealed) => IsRevealed = revealed;
        public void MoveTo(Vector3 localPosition, float headingDegrees) => LocalPosition = localPosition;
        public void SetEmerged(float fraction) { }
        public event Action<IMonster> Damaged;
        public event Action<IMonster> Died;

        public void ApplyDamage(float amount)
        {
            if (!IsAlive || !(amount > 0f)) return;
            Health = Mathf.Max(0f, Health - amount);
            Damaged?.Invoke(this);
            if (!IsAlive) Died?.Invoke(this);
        }
    }

    public class MultiMonsterSelectTests
    {
        static readonly Vector3 Eye = new Vector3(0f, 5f, 0f);

        static Vector3 Towards(Vector3 to) => (to - Eye).normalized;

        // A vertical wall at z, from x0 to x1, ground to h, front face looking south (at the eye).
        static LayerMesh Wall(float z, float x0, float x1, float h)
            => new LayerMesh
            {
                Layer = "building",
                Material = "test",
                Positions = new[] { x0, 0, z, x0, h, z, x1, h, z, x1, 0, z },
                Indices = new[] { 0, 1, 2, 0, 2, 3 },
            };

        static int Select(Vector3 target, IReadOnlyList<IMonster> monsters, out TapResult result,
            float assistTan = 0f, params LayerMesh[] layers)
            => MonsterHitTest.Select(Eye, Towards(target), monsters, assistTan, layers, out result);

        [Test]
        public void TwoMonstersSideBySide_TheTappedOneIsChosen()
        {
            var monsters = new IMonster[] { new FakeMonster(-30f, 60f), new FakeMonster(30f, 60f) };
            Assert.AreEqual(0, Select(new Vector3(-30f, 7f, 60f), monsters, out TapResult result));
            Assert.AreEqual(TapResult.Hit, result);
            Assert.AreEqual(1, Select(new Vector3(30f, 7f, 60f), monsters, out result));
            Assert.AreEqual(TapResult.Hit, result);
            Assert.AreEqual(-1, Select(new Vector3(0f, 7f, 60f), monsters, out result));
            Assert.AreEqual(TapResult.Miss, result);
        }

        [Test]
        public void TwoMonstersInLine_TheNearerOneTakesTheHit_WhateverTheListOrder()
        {
            var near = new FakeMonster(0f, 60f);
            var far = new FakeMonster(0f, 110f);
            var chest = new Vector3(0f, 7f, 110f);
            Assert.AreEqual(0, Select(chest, new IMonster[] { near, far }, out TapResult result));
            Assert.AreEqual(TapResult.Hit, result);
            Assert.AreEqual(1, Select(chest, new IMonster[] { far, near }, out result));
            Assert.AreEqual(TapResult.Hit, result);
        }

        [Test]
        public void AMonsterDoesNotShieldTheOneBehindIt()
        {
            // Only buildings block. Once the near one is dead the very same tap reaches the far
            // one, and while both live the far one is never reported as Blocked.
            var near = new FakeMonster(0f, 60f);
            var far = new FakeMonster(0f, 110f);
            var monsters = new IMonster[] { near, far };
            var chest = new Vector3(0f, 7f, 110f);

            Assert.AreEqual(0, Select(chest, monsters, out TapResult result));
            Assert.AreEqual(TapResult.Hit, result);
            near.Health = 0f;
            Assert.AreEqual(1, Select(chest, monsters, out result));
            Assert.AreEqual(TapResult.Hit, result);

            // The far one alone, with the near one standing in the ray: tested on its own it is a Hit.
            Assert.AreEqual(TapResult.Hit, MonsterHitTest.Evaluate(Eye, Towards(chest), far.LocalPosition,
                far.HeightMetres, far.RadiusMetres, 0f, null));
        }

        [Test]
        public void NearMonsterBehindABuilding_FarMonsterInTheOpen_TheFarOneIsHit()
        {
            // The wall (x -20..6 at z 50) hides the whole near monster. The tap goes past the
            // wall's edge through open air: within aim assist of the hidden near monster (Blocked
            // on its own), and straight into the far monster standing further along the same ray.
            LayerMesh wall = Wall(50f, -20f, 6f, 40f);
            var near = new FakeMonster(0f, 60f);
            var far = new FakeMonster(15.6f, 120f);
            var target = new Vector3(7.8f, 7f, 60f);
            const float assist = 0.1f;

            Assert.AreEqual(TapResult.Blocked, MonsterHitTest.Evaluate(Eye, Towards(target), near.LocalPosition,
                near.HeightMetres, near.RadiusMetres, assist, new[] { wall }));

            Assert.AreEqual(1, Select(target, new IMonster[] { near, far }, out TapResult result, assist, wall));
            Assert.AreEqual(TapResult.Hit, result);
            Assert.AreEqual(0, Select(target, new IMonster[] { far, near }, out result, assist, wall));
            Assert.AreEqual(TapResult.Hit, result);

            // Without the wall the near one is in reach and nearer: it takes the hit.
            Assert.AreEqual(0, Select(target, new IMonster[] { near, far }, out result, assist));
            Assert.AreEqual(TapResult.Hit, result);
        }

        [Test]
        public void EveryMonsterOnTheRayBehindABuilding_IsBlocked()
        {
            LayerMesh wall = Wall(50f, -40f, 40f, 60f);
            var monsters = new IMonster[] { new FakeMonster(0f, 60f), new FakeMonster(0f, 110f), new FakeMonster(30f, 60f) };
            Assert.AreEqual(-1, Select(new Vector3(0f, 7f, 60f), monsters, out TapResult result, 0f, wall));
            Assert.AreEqual(TapResult.Blocked, result);
            // Elsewhere on the wall, near no monster: a plain miss.
            Assert.AreEqual(-1, Select(new Vector3(-30f, 7f, 60f), monsters, out result, 0f, wall));
            Assert.AreEqual(TapResult.Miss, result);
        }

        [Test]
        public void BlockedTapsStayBlocked_EvenWhenAnotherMonsterIsVisibleElsewhere()
        {
            // The wall hides the west monster only. Tapping it is Blocked; the visible east one
            // is not hit by that tap.
            LayerMesh wall = Wall(50f, -45f, -15f, 60f);
            var west = new FakeMonster(-30f, 60f);
            var east = new FakeMonster(30f, 60f);
            var monsters = new IMonster[] { west, east };
            Assert.AreEqual(-1, Select(new Vector3(-30f, 7f, 60f), monsters, out TapResult result, 0f, wall));
            Assert.AreEqual(TapResult.Blocked, result);
            Assert.AreEqual(1, Select(new Vector3(30f, 7f, 60f), monsters, out result, 0f, wall));
            Assert.AreEqual(TapResult.Hit, result);
        }

        [Test]
        public void DeadNullAndBurrowedMonsters_AreSkipped()
        {
            var dead = new FakeMonster(0f, 60f) { Health = 0f };
            var burrowed = new FakeMonster(0f, 80f) { HeightMetres = 0f };
            var alive = new FakeMonster(0f, 110f);
            var monsters = new IMonster[] { dead, null, burrowed, alive };
            Assert.AreEqual(3, Select(new Vector3(0f, 7f, 110f), monsters, out TapResult result));
            Assert.AreEqual(TapResult.Hit, result);

            Assert.AreEqual(-1, Select(new Vector3(0f, 7f, 60f), new IMonster[] { dead, null }, out result));
            Assert.AreEqual(TapResult.Miss, result);
        }

        [Test]
        public void NoMonsters_Misses()
        {
            Assert.AreEqual(-1, MonsterHitTest.Select(Eye, Vector3.forward, null, 0f, null, out TapResult result));
            Assert.AreEqual(TapResult.Miss, result);
            Assert.AreEqual(-1, MonsterHitTest.Select(Eye, Vector3.forward, new List<IMonster>(), 0f, null, out result));
            Assert.AreEqual(TapResult.Miss, result);
        }

        [Test]
        public void ThreeHitsKillTheChosenMonster_AndOnlyThatOne()
        {
            var a = new FakeMonster(-30f, 60f);
            var b = new FakeMonster(30f, 60f);
            var monsters = new List<IMonster> { a, b };
            var target = new Vector3(30f, 7f, 60f);
            for (int i = 0; i < 3; i++)
            {
                int index = Select(target, monsters, out _);
                Assert.AreEqual(1, index, "tap " + i);
                monsters[index].ApplyDamage(1f);
            }
            Assert.IsFalse(b.IsAlive);
            Assert.AreEqual(3f, a.Health);
            // A fourth tap on the same place finds nothing left to hit.
            Assert.AreEqual(-1, Select(target, monsters, out TapResult result));
            Assert.AreEqual(TapResult.Miss, result);
        }

        [Test]
        public void EvaluateReportsTheDistanceAlongTheRay()
        {
            var feet = new Vector3(0f, 0f, 60f);
            var direction = Towards(new Vector3(0f, 5f, 60f)); // level, straight north
            Assert.AreEqual(TapResult.Hit, MonsterHitTest.Evaluate(Eye, direction, feet, 15f, 4.2f, 0f, null, out float distance));
            Assert.AreEqual(60f - 4.2f, distance, 1e-2f);
        }

        [Test]
        public void Select_DoesNotAllocate()
        {
            var layers = new[] { Wall(50f, -20f, 6f, 40f) };
            var monsters = new List<IMonster> { new FakeMonster(0f, 60f), new FakeMonster(15.6f, 120f), new FakeMonster(-40f, 90f) };
            Vector3 direction = Towards(new Vector3(7.8f, 7f, 60f));
            MonsterHitTest.Select(Eye, direction, monsters, 0.1f, layers, out _); // warm up
            Assert.That(() =>
            {
                for (int i = 0; i < 50; i++) MonsterHitTest.Select(Eye, direction, monsters, 0.1f, layers, out _);
            }, Is.Not.AllocatingGCMemory());
        }
    }

    public class RoundSpawnerTests
    {
        const float Separation = 25f;
        static readonly Vector2 South = new Vector2(0f, -200f);

        static MonsterBrain Brain(LocalScene scene, System.Random random, float fallbackRadius = 150f)
        {
            var brain = new MonsterBrain(new MonsterBrainSettings { patrolAfterSeconds = 0f, peekMetres = 0f }, random);
            brain.SetBody(Fixtures.MonsterHeight, Fixtures.MonsterRadius);
            brain.SetScene(scene, fallbackRadius);
            return brain;
        }

        static List<MonsterBrain> PlaceRound(LocalScene scene, int count, int seed, float fallbackRadius = 150f)
        {
            var random = new System.Random(seed);
            var placed = new List<MonsterBrain>();
            for (int i = 0; i < count; i++)
            {
                MonsterBrain brain = Brain(scene, random, fallbackRadius);
                Vector2 point = RoundSpawner.Place(brain, placed, South, Separation, i == 0 ? new Vector2(10f, 10f) : (Vector2?)null);
                Assert.AreEqual(point, brain.Position);
                Assert.AreEqual(MonsterState.Hiding, brain.State);
                placed.Add(brain);
            }
            return placed;
        }

        // A 5 x 5 grid of 20 m tall-enough blocks, 50 m apart, over the 150 m area.
        static LocalScene City()
        {
            var buildings = new List<BuildingInfo>();
            for (int ix = -2; ix <= 2; ix++)
            {
                for (int iz = -2; iz <= 2; iz++)
                    buildings.Add(Fixtures.Box(ix * 50f - 10f, iz * 50f - 10f, ix * 50f + 10f, iz * 50f + 10f, 30f, ix + "," + iz));
            }
            return Fixtures.Scene(150f, buildings.ToArray());
        }

        [Test]
        public void ThreeMonsters_HideBehindDifferentBuildings_AtLeast25mApart()
        {
            LocalScene scene = City();
            for (int seed = 1; seed <= 40; seed++)
            {
                List<MonsterBrain> brains = PlaceRound(scene, 3, seed);
                Assert.GreaterOrEqual(RoundSpawner.SmallestGap(brains), Separation - 1e-3f, "seed " + seed);
                for (int i = 0; i < brains.Count; i++)
                {
                    Assert.IsNotNull(brains[i].SpotBuilding, "seed " + seed);
                    Assert.IsTrue(SpawnPointPicker.IsInside(brains[i].Position, 150f), "seed " + seed);
                    Assert.IsFalse(Fixtures.InsideAnyBox(scene.Buildings, brains[i].Position), "seed " + seed);
                    for (int k = i + 1; k < brains.Count; k++)
                        Assert.AreNotSame(brains[i].SpotBuilding, brains[k].SpotBuilding, "seed " + seed);
                }
            }
        }

        [Test]
        public void EightMonsters_StillGetBuildingsOfTheirOwn()
        {
            LocalScene scene = City();
            for (int seed = 1; seed <= 10; seed++)
            {
                List<MonsterBrain> brains = PlaceRound(scene, 8, seed);
                var used = new HashSet<BuildingInfo>();
                for (int i = 0; i < brains.Count; i++) Assert.IsTrue(used.Add(brains[i].SpotBuilding), "seed " + seed);
                Assert.GreaterOrEqual(RoundSpawner.SmallestGap(brains), Separation - 1e-3f, "seed " + seed);
            }
        }

        [Test]
        public void OneBuildingOnly_TheRoundStillStartsWithItsFullCount()
        {
            // Nothing else to hide behind: the monsters share the building rather than not appear.
            LocalScene scene = Fixtures.Scene(150f, new[] { Fixtures.Box(-10f, 20f, 10f, 40f, 30f, "only") });
            for (int seed = 1; seed <= 20; seed++)
            {
                List<MonsterBrain> brains = PlaceRound(scene, 3, seed);
                Assert.AreEqual(3, brains.Count);
                for (int i = 0; i < brains.Count; i++)
                {
                    Assert.IsTrue(SpawnPointPicker.IsInside(brains[i].Position, 150f), "seed " + seed);
                    Assert.IsFalse(Fixtures.InsideAnyBox(scene.Buildings, brains[i].Position), "seed " + seed);
                }
            }
        }

        [Test]
        public void NoBuildings_FirstOnThePreferredPoint_OthersOnFreeGroundApart()
        {
            LocalScene scene = Fixtures.Scene(150f);
            for (int seed = 1; seed <= 40; seed++)
            {
                List<MonsterBrain> brains = PlaceRound(scene, 3, seed);
                Assert.AreEqual(new Vector2(10f, 10f), brains[0].Position);
                Assert.GreaterOrEqual(RoundSpawner.SmallestGap(brains), Separation - 1e-3f, "seed " + seed);
                for (int i = 0; i < brains.Count; i++)
                {
                    Assert.IsNull(brains[i].SpotBuilding);
                    Assert.IsTrue(SpawnPointPicker.IsInside(brains[i].Position, 150f), "seed " + seed);
                }
            }
        }

        [Test]
        public void NoSceneAtAll_StillPlacesEveryMonsterInsideTheArea()
        {
            for (int seed = 1; seed <= 10; seed++)
            {
                List<MonsterBrain> brains = PlaceRound(null, 3, seed, fallbackRadius: 50f);
                for (int i = 0; i < brains.Count; i++) Assert.IsTrue(SpawnPointPicker.IsInside(brains[i].Position, 50f), "seed " + seed);
                Assert.GreaterOrEqual(RoundSpawner.SmallestGap(brains), Separation - 1e-3f, "seed " + seed);
            }
        }

        [Test]
        public void AreaTooSmallForTheSeparation_GetsAsFarApartAsItCan_WithoutFailing()
        {
            // Usable radius 8 m: 25 m apart is impossible. All five still stand inside the area.
            LocalScene scene = Fixtures.Scene(10f);
            for (int seed = 1; seed <= 10; seed++)
            {
                List<MonsterBrain> brains = PlaceRound(scene, 5, seed, fallbackRadius: 10f);
                Assert.AreEqual(5, brains.Count);
                for (int i = 0; i < brains.Count; i++) Assert.IsTrue(SpawnPointPicker.IsInside(brains[i].Position, 10f), "seed " + seed);
            }
        }

        [Test]
        public void ZeroRadius_PutsEveryoneOnTheCentre()
        {
            List<MonsterBrain> brains = PlaceRound(Fixtures.Scene(0f), 3, 5, fallbackRadius: 0f);
            for (int i = 0; i < brains.Count; i++) Assert.AreEqual(Vector2.zero, brains[i].Position);
        }

        [Test]
        public void PlacedListMayHoldNullsAndTheBrainItself()
        {
            LocalScene scene = City();
            var random = new System.Random(3);
            MonsterBrain first = Brain(scene, random);
            RoundSpawner.Place(first, null, South, Separation);
            MonsterBrain second = Brain(scene, random);
            var placed = new List<MonsterBrain> { null, second, first, null };
            RoundSpawner.Place(second, placed, South, Separation);
            Assert.GreaterOrEqual(Vector2.Distance(first.Spot, second.Spot), Separation - 1e-3f);
            Assert.AreNotSame(first.SpotBuilding, second.SpotBuilding);
        }

        [Test]
        public void BeginAt_StandsOnTheGivenSpot_Hiding()
        {
            LocalScene scene = City();
            MonsterBrain brain = Brain(scene, new System.Random(1));
            brain.Begin(South, null, 0f);
            BuildingInfo building = scene.Buildings[7];
            var spot = new Vector2(building.CentreX, building.MaxZ + 6f);
            Vector2 point = brain.BeginAt(spot, new Vector2(0f, 1f), building);
            Assert.AreEqual(spot, point);
            Assert.AreEqual(spot, brain.Spot);
            Assert.AreEqual(spot, brain.Position);
            Assert.AreSame(building, brain.SpotBuilding);
            Assert.AreEqual(new Vector2(0f, 1f), brain.SpotAway);
            Assert.AreEqual(MonsterState.Hiding, brain.State);
            Assert.AreEqual(MoveKind.None, brain.Move);
            Assert.AreEqual(1f, brain.Emerged);
            Assert.AreEqual(180f, Mathf.Abs(brain.HeadingDegrees), 1e-3f, "looks back at the viewer");
        }

        [Test]
        public void SharedRoadGraph_IsUsedByEveryBrainOfTheRound()
        {
            var roads = new[] { Fixtures.Line(new Vector2(-100f, 0f), new Vector2(100f, 0f)) };
            LocalScene scene = Fixtures.Scene(150f, new[] { Fixtures.Box(-60f, 10f, -40f, 25f), Fixtures.Box(40f, 10f, 60f, 25f) }, roads);
            RoadGraph shared = MonsterBrain.BuildRoads(scene, 150f);
            Assert.IsNotNull(shared);
            var random = new System.Random(2);
            var a = new MonsterBrain(null, random);
            var b = new MonsterBrain(null, random);
            a.SetScene(scene, 150f, shared);
            b.SetScene(scene, 150f, shared);
            Assert.AreSame(shared, a.Roads);
            Assert.AreSame(shared, b.Roads);
            Assert.IsNull(MonsterBrain.BuildRoads(null, 150f));
            a.SetScene(null, 150f, shared);
            Assert.IsFalse(a.HasRoads, "no scene, no roads");
        }

        // ---- Area change under a running round ------------------------------------------------

        [Test]
        public void AreaChange_MonstersInsideTheNewAreaStay_OnesOutsideAreMovedInside()
        {
            // 250 m area: one monster hides near the centre, one far out.
            BuildingInfo centre = Fixtures.Box(-10f, 10f, 10f, 30f, 30f, "centre");
            BuildingInfo farOut = Fixtures.Box(140f, 100f, 160f, 120f, 30f, "far");
            BuildingInfo other = Fixtures.Box(-50f, -40f, -30f, -20f, 30f, "other");
            LocalScene big = Fixtures.Scene(250f, new[] { centre, farOut, other });
            var random = new System.Random(4);
            MonsterBrain inner = Brain(big, random, 250f);
            MonsterBrain outer = Brain(big, random, 250f);
            inner.BeginAt(new Vector2(0f, 36f), new Vector2(0f, 1f), centre);
            outer.BeginAt(new Vector2(165f, 125f), new Vector2(0.7f, 0.7f), farOut);

            // Area − to 100 m: the far building is no longer in the scene.
            LocalScene small = Fixtures.Scene(100f, new[] { centre, other });
            inner.SetScene(small, 100f);
            outer.SetScene(small, 100f);
            Assert.IsTrue(SpawnPointPicker.IsInside(inner.Position, 100f));
            Assert.IsFalse(SpawnPointPicker.IsInside(outer.Position, 100f));

            Vector2 before = inner.Position;
            inner.SceneChanged(South);
            Assert.AreEqual(before, inner.Position, "the one inside keeps its real-world spot");
            Assert.AreEqual(MonsterState.Hiding, inner.State);

            var placed = new List<MonsterBrain> { inner };
            Vector2 moved = RoundSpawner.Place(outer, placed, South, Separation);
            Assert.IsTrue(SpawnPointPicker.IsInside(moved, 100f), "the one outside comes inside");
            Assert.GreaterOrEqual(Vector2.Distance(moved, inner.Position), Separation - 1e-3f);
            Assert.IsFalse(Fixtures.InsideAnyBox(small.Buildings, moved));
            Assert.AreEqual(MonsterState.Hiding, outer.State);
        }
    }

    public class BurstSimTests
    {
        [Test]
        public void Burst_FliesOut_StaysAboveTheGround_AndEnds()
        {
            var sim = new BurstSim();
            Assert.IsFalse(sim.Alive);
            var centre = new Vector3(20f, 9f, -30f);
            sim.Start(centre, 12, 22f, 60f, 0.5f, 0.8f, new System.Random(1));
            Assert.IsTrue(sim.Alive);
            Assert.AreEqual(12, sim.Count);
            for (int i = 0; i < sim.Count; i++) Assert.AreEqual(centre, sim.Position(i));

            float furthest = 0f;
            int steps = 0;
            while (sim.Step(1f / 60f))
            {
                steps++;
                for (int i = 0; i < sim.Count; i++)
                {
                    Vector3 p = sim.Position(i);
                    Assert.GreaterOrEqual(p.y, 0f, "never under the ground plane");
                    Assert.GreaterOrEqual(sim.SizeNow(i), 0f);
                    Assert.LessOrEqual(sim.SizeNow(i), 0.8f + 1e-4f);
                    furthest = Mathf.Max(furthest, Vector3.Distance(p, centre));
                }
                Assert.Less(steps, 1000);
            }
            Assert.AreEqual(0.5f, steps / 60f, 0.05f, "ends after its lifetime");
            Assert.Greater(furthest, 2f, "the bits really move");
            Assert.Less(furthest, 22f, "and stay near the monster");
            Assert.IsFalse(sim.Alive);
            Assert.AreEqual(1f, sim.Progress);
            Assert.AreEqual(0f, sim.SizeNow(0), "nothing left to draw");
            Assert.IsFalse(sim.Step(1f));
        }

        [Test]
        public void Bits_ShrinkOverTheLifetime()
        {
            var sim = new BurstSim();
            sim.Start(Vector3.up * 5f, 4, 10f, 30f, 1f, 1f, new System.Random(2));
            float start = sim.SizeNow(0);
            sim.Step(0.5f);
            Assert.AreEqual(start * 0.5f, sim.SizeNow(0), 1e-4f);
            sim.Step(0.4f);
            Assert.AreEqual(start * 0.1f, sim.SizeNow(0), 1e-4f);
        }

        [Test]
        public void Count_IsClamped_AndAnEmptyBurstIsOverAtOnce()
        {
            var sim = new BurstSim();
            sim.Start(Vector3.zero, 500, 10f, 30f, 1f, 1f, new System.Random(3));
            Assert.AreEqual(BurstSim.MaxBits, sim.Count);
            sim.Start(Vector3.zero, 0, 10f, 30f, 1f, 1f, new System.Random(3));
            Assert.IsFalse(sim.Alive);
            sim.Start(Vector3.zero, -4, 10f, 30f, 1f, 1f, new System.Random(3));
            Assert.AreEqual(0, sim.Count);
        }

        [Test]
        public void Stop_EndsItNow_AndItCanStartAgain()
        {
            var sim = new BurstSim();
            sim.Start(Vector3.zero, 8, 10f, 30f, 1f, 1f, new System.Random(4));
            sim.Step(0.1f);
            sim.Stop();
            Assert.IsFalse(sim.Alive);
            Assert.IsFalse(sim.Step(0.1f));
            sim.Start(new Vector3(1f, 2f, 3f), 8, 10f, 30f, 1f, 1f, new System.Random(4));
            Assert.IsTrue(sim.Alive);
            Assert.AreEqual(0f, sim.Progress);
            Assert.AreEqual(new Vector3(1f, 2f, 3f), sim.Position(7));
        }

        [Test]
        public void StartAndStep_DoNotAllocate()
        {
            var sim = new BurstSim();
            var random = new System.Random(5);
            sim.Start(Vector3.zero, 30, 30f, 60f, 1f, 1f, random);
            Assert.That(() =>
            {
                for (int round = 0; round < 5; round++)
                {
                    sim.Start(new Vector3(3f, 8f, 4f), 30, 30f, 60f, 1f, 1f, random);
                    for (int i = 0; i < 80; i++) sim.Step(1f / 60f);
                }
            }, Is.Not.AllocatingGCMemory());
        }

        [Test]
        public void BurstEffect_ShowsWhilePlaying_AndHidesItselfOnStop()
        {
            var root = new GameObject("map root (test)");
            try
            {
                root.transform.localScale = Vector3.one / 150f;
                var go = new GameObject("Burst");
                go.transform.SetParent(root.transform, false);
                var burst = go.AddComponent<BurstEffect>();
                burst.Initialize(null);
                Assert.IsFalse(go.activeSelf, "idle until played");
                Assert.IsFalse(burst.IsPlaying);

                burst.Play(new Vector3(10f, 8f, -5f), 10, 20f, 60f, 0.5f, 0.8f, new Color32(80, 200, 70, 255), false, new System.Random(1));
                Assert.IsTrue(go.activeSelf);
                Assert.IsTrue(burst.IsPlaying);
                // In map-root local metres at the map root's origin: zoom and the anchor apply.
                Assert.AreSame(root.transform, go.transform.parent);
                Assert.AreEqual(Vector3.zero, go.transform.localPosition);
                Assert.AreEqual(Vector3.one, go.transform.localScale);
                Mesh mesh = go.GetComponent<MeshFilter>().sharedMesh;
                Assert.AreEqual(BurstSim.MaxBits * 6, mesh.vertexCount);
                Assert.AreEqual(BurstSim.MaxBits * 6, mesh.colors32.Length);
                Assert.AreEqual(BurstSim.MaxBits * 24, mesh.triangles.Length);
                var renderer = go.GetComponent<MeshRenderer>();
                Assert.AreEqual(BurstEffect.ShaderName, renderer.sharedMaterial.shader.name);

                burst.Stop();
                Assert.IsFalse(go.activeSelf);
                Assert.IsFalse(burst.IsPlaying);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }
    }

    public class ProceduralSoundTests
    {
        static void CheckClip(string name, float[] samples, float minSeconds, float maxSeconds)
        {
            Assert.IsNotNull(samples, name);
            float seconds = samples.Length / (float)ProceduralSound.SampleRate;
            Assert.GreaterOrEqual(seconds, minSeconds, name + " length");
            Assert.LessOrEqual(seconds, maxSeconds, name + " length");
            float peak = 0f;
            for (int i = 0; i < samples.Length; i++)
            {
                Assert.IsFalse(float.IsNaN(samples[i]), name);
                Assert.LessOrEqual(Mathf.Abs(samples[i]), 1f, name + " range");
                peak = Mathf.Max(peak, Mathf.Abs(samples[i]));
            }
            Assert.Greater(peak, 0.25f, name + " is not silent");
            Assert.AreEqual(0f, samples[0], 1e-6f, name + " starts at zero (no click)");
            Assert.AreEqual(0f, samples[samples.Length - 1], 1e-6f, name + " ends at zero (no click)");
        }

        [Test]
        public void AllFourSounds_AreShort_InRange_AndClickFree()
        {
            CheckClip("hit", ProceduralSound.Hit(), 0.05f, 0.2f);
            CheckClip("kill", ProceduralSound.Kill(), 0.3f, 0.8f);
            CheckClip("reveal", ProceduralSound.Reveal(), 0.3f, 0.8f);
            CheckClip("win", ProceduralSound.Win(), 0.6f, 1.5f);
        }

        [Test]
        public void TheKillIsLongerThanTheHit_AndTheSoundsAreTheSameEveryTime()
        {
            Assert.Greater(ProceduralSound.Kill().Length, ProceduralSound.Hit().Length * 2);
            CollectionAssert.AreEqual(ProceduralSound.Hit(), ProceduralSound.Hit());
            CollectionAssert.AreEqual(ProceduralSound.Kill(), ProceduralSound.Kill());
        }
    }

    public class RoundHudViewTests
    {
        GameObject _root;
        RoundHudView _view;
        GameObject _hudPanel, _winPanel, _blocker;
        Text _hudText, _winTitle, _winBody;

        [SetUp]
        public void SetUp()
        {
            _root = new GameObject("hud (test)");
            _hudPanel = Child("hud panel");
            _winPanel = Child("win panel");
            _blocker = Child("win blocker");
            _hudText = Child("hud text").AddComponent<Text>();
            _winTitle = Child("win title").AddComponent<Text>();
            _winBody = Child("win body").AddComponent<Text>();
            _hudPanel.SetActive(false);
            _winPanel.SetActive(false);
            _blocker.SetActive(false);
            _view = _root.AddComponent<RoundHudView>();
            _view.Configure(_hudPanel, _hudText, _winPanel, _blocker, _winTitle, _winBody);
        }

        [TearDown]
        public void TearDown() => UnityEngine.Object.DestroyImmediate(_root);

        GameObject Child(string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(_root.transform, false);
            return go;
        }

        [Test]
        public void ShowRound_ShowsTheLine_AndRewritesItOnlyWhenTheValueChanges()
        {
            _view.ShowRound(3, 3, 0);
            Assert.IsTrue(_view.IsHudVisible);
            Assert.AreEqual("Monsters left: 3 / 3   0:00", _hudText.text);

            // Same value again: the Text is left alone (a marker written by hand survives).
            _hudText.text = "untouched";
            _view.ShowRound(3, 3, 0);
            Assert.AreEqual("untouched", _hudText.text);
            Assert.That(() =>
            {
                for (int i = 0; i < 100; i++) _view.ShowRound(3, 3, 0);
            }, Is.Not.AllocatingGCMemory());

            _view.ShowRound(3, 3, 1);
            Assert.AreEqual("Monsters left: 3 / 3   0:01", _hudText.text);
            _view.ShowRound(2, 3, 1);
            Assert.AreEqual("Monsters left: 2 / 3   0:01", _hudText.text);
            _view.ShowRound(2, 3, 75);
            Assert.AreEqual("Monsters left: 2 / 3   1:15", _view.HudText);
        }

        [Test]
        public void HideRound_ThenShowingTheSameValue_WritesItAgain()
        {
            _view.ShowRound(1, 3, 9);
            _view.HideRound();
            Assert.IsFalse(_view.IsHudVisible);
            _hudText.text = "stale";
            _view.ShowRound(1, 3, 9);
            Assert.IsTrue(_view.IsHudVisible);
            Assert.AreEqual("Monsters left: 1 / 3   0:09", _hudText.text);
        }

        [Test]
        public void ShowWin_PutsUpThePanelAndTheBlocker_WithTimeAndBest()
        {
            _view.ShowWin(65f, 48f, false);
            Assert.IsTrue(_view.IsWinVisible);
            Assert.IsTrue(_blocker.activeSelf, "the blocker keeps taps from the game");
            Assert.AreEqual("City saved!", _winTitle.text);
            Assert.AreEqual("Time 1:05\nBest 0:48", _view.WinBodyText);

            _view.ShowWin(40f, 40f, true);
            Assert.AreEqual("Time 0:40\nNew best time!", _winBody.text);

            _view.HideWin();
            Assert.IsFalse(_view.IsWinVisible);
            Assert.IsFalse(_blocker.activeSelf);
        }

        [Test]
        public void HideAll_IsWhatResetDoes_NothingOfTheRoundStays()
        {
            _view.ShowRound(2, 3, 30);
            _view.ShowWin(30f, 30f, true);
            _view.HideAll();
            Assert.IsFalse(_view.IsHudVisible);
            Assert.IsFalse(_view.IsWinVisible);
            Assert.IsFalse(_blocker.activeSelf);
        }

        [Test]
        public void UnwiredView_DoesNothingAndDoesNotThrow()
        {
            var bare = new GameObject("bare hud (test)");
            try
            {
                var view = bare.AddComponent<RoundHudView>();
                view.ShowRound(1, 3, 5);
                view.ShowWin(5f, 5f, true);
                view.HideAll();
                Assert.IsFalse(view.IsHudVisible);
                Assert.IsFalse(view.IsWinVisible);
                Assert.IsNull(view.HudText);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(bare);
            }
        }
    }
}
