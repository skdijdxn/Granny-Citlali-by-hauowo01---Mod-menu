using System;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;
using UnityStandardAssets.Characters.FirstPerson;

// Easter egg & achievement ("are you here?"):
// If the player stands completely still for 60 seconds during active gameplay, Citlali walks over and
// circles around the player. Once Citlali completes 3 full laps (1080 degrees), unlocks "are you here?"
// and releases her back to normal AI cleanly (with a brief grace window). Moving resets the idle timer
// and cancels circling immediately.
internal static class MiSideIdleCircle
{
    private const float IdleTriggerSeconds = 60.0f;
    private const float MoveResetDist = 0.40f;
    private const float OrbitRadiusPrimary = 4.6f;
    private const float OrbitApproachThreshold = 6.4f;
    private const float RequiredTotalDegrees = 1080.0f; // 3 full 360-degree laps
    private const float PostUnlockGraceSeconds = 2.5f;

    internal static Action<string> Log;
    internal static bool IsCirclingActive => circlingActive || graceTimer > 0f;

    private static int sceneHandle = int.MinValue;
    private static bool hasAnchor;
    private static Vector2 anchorXZ;
    private static float idleTimer;
    private static bool unlockedThisRun;

    private static bool circlingActive;
    private static bool inOrbitPhase;
    private static float prevAngleDeg;
    private static float accumulatedDeg;
    private static float orbitWaypointTimer;
    private static float graceTimer;
    private static float savedSpeed = -1f;
    private static float savedStoppingDist = -1f;
    private static EnemyAIGranny activeAi;

    private static void ResetRunState()
    {
        RestoreAiIfNeeded();
        hasAnchor = false;
        idleTimer = 0f;
        unlockedThisRun = false;
        circlingActive = false;
        inOrbitPhase = false;
        accumulatedDeg = 0f;
        orbitWaypointTimer = 0f;
        graceTimer = 0f;
        activeAi = null;
    }

    private static void RestoreAiIfNeeded()
    {
        if (activeAi != null)
        {
            try
            {
                var agent = activeAi.navComponent ?? activeAi.GetComponent<NavMeshAgent>();
                if (agent != null && savedSpeed > 0f)
                {
                    agent.speed = savedSpeed;
                    if (savedStoppingDist >= 0f) agent.stoppingDistance = savedStoppingDist;
                }
                activeAi.dontHitPlayer = false;
            }
            catch { }
        }
        savedSpeed = -1f;
        savedStoppingDist = -1f;
        circlingActive = false;
        inOrbitPhase = false;
        accumulatedDeg = 0f;
        activeAi = null;
    }

    private static bool SampleOrbitPoint(Vector3 playerPos, float angleDeg, out Vector3 targetPos)
    {
        float rad = angleDeg * Mathf.Deg2Rad;
        Vector3 dir = new Vector3(Mathf.Cos(rad), 0f, Mathf.Sin(rad));
        float[] radii = { OrbitRadiusPrimary, 3.5f, 2.6f, 5.6f };
        for (int i = 0; i < radii.Length; i++)
        {
            Vector3 cand = playerPos + dir * radii[i];
            if (NavMesh.SamplePosition(cand, out NavMeshHit hit, 2.2f, NavMesh.AllAreas))
            {
                if (Mathf.Abs(hit.position.y - playerPos.y) < 3.2f)
                {
                    targetPos = hit.position;
                    return true;
                }
            }
        }
        targetPos = playerPos;
        return false;
    }

    internal static void Update()
    {
        var sc = SceneManager.GetActiveScene();
        if (sc.handle != sceneHandle)
        {
            ResetRunState();
            sceneHandle = sc.handle;
        }
        if (!sc.IsValid() || !sc.isLoaded || sc.name != "Scene") return;

        if (MiSideBadEnding.IsActive || MiSideGoodEnding.IsActive || Time.timeScale <= 0.01f)
        {
            if (circlingActive) RestoreAiIfNeeded();
            return;
        }

        float dt = Time.deltaTime;
        if (graceTimer > 0f)
        {
            graceTimer = Mathf.Max(0f, graceTimer - dt);
            var stGrace = Fast.Find<startNewDay>();
            var gAi = stGrace != null && stGrace.Granny != null ? stGrace.Granny.GetComponent<EnemyAIGranny>() : null;
            if (gAi != null)
            {
                gAi.dontHitPlayer = graceTimer > 0f;
                gAi.startAttack = false;
                gAi.attackingPlayer = false;
                gAi.GrannyGonnaSmack = false;
            }
        }

        if (unlockedThisRun) return;

        var starter = Fast.Find<startNewDay>();
        if (starter == null || starter.Player == null || !starter.Player.activeInHierarchy) return;

        var fps = starter.Player.GetComponent<FirstPersonController_Egen>();
        if (fps == null || fps.playerCaught || fps.ragdollIsHere || CitlaliAnimExtras.IsHitCameraActive)
        {
            if (circlingActive) RestoreAiIfNeeded();
            hasAnchor = false;
            idleTimer = 0f;
            return;
        }

        // Ignore bed wake-up / day transition blackout
        var ed = Fast.Find<endDay>();
        if (ed != null && ed.enDayStart)
        {
            if (circlingActive) RestoreAiIfNeeded();
            hasAnchor = false;
            idleTimer = 0f;
            return;
        }

        Vector3 pPos = starter.Player.transform.position;
        Vector2 curXZ = new Vector2(pPos.x, pPos.z);
        if (!hasAnchor)
        {
            anchorXZ = curXZ;
            hasAnchor = true;
            idleTimer = 0f;
            return;
        }

        if (Vector2.Distance(curXZ, anchorXZ) >= MoveResetDist)
        {
            anchorXZ = curXZ;
            idleTimer = 0f;
            if (circlingActive)
            {
                Log?.Invoke("[IdleCircle] Player moved -> cancelled circling.");
                RestoreAiIfNeeded();
            }
            return;
        }

        idleTimer += dt;
        if (idleTimer < IdleTriggerSeconds) return;

        // Player has stood completely still for 60s! Drive Citlali to walk 3 laps around the player.
        var grannyGo = starter.Granny;
        if (grannyGo == null || !grannyGo.activeInHierarchy) return;
        var ai = grannyGo.GetComponent<EnemyAIGranny>();
        if (ai == null || !ai.enabled || ai.ragdollSpawn || ai.hitByGun || ai.hitByArrow || ai.hitByCar || ai.bastuKilled)
        {
            if (circlingActive) RestoreAiIfNeeded();
            return;
        }
        var agent = ai.navComponent ?? grannyGo.GetComponent<NavMeshAgent>();
        if (agent == null || !agent.enabled || !agent.isOnNavMesh) return;

        if (!circlingActive)
        {
            circlingActive = true;
            inOrbitPhase = false;
            accumulatedDeg = 0f;
            orbitWaypointTimer = 0f;
            activeAi = ai;
            savedSpeed = agent.speed;
            savedStoppingDist = agent.stoppingDistance;
            Log?.Invoke("[IdleCircle] Player idle 60s -> Citlali approaching to circle player for 3 laps!");
        }

        // Suppress attacks cleanly while Citlali walks circles around the player
        ai.dontHitPlayer = true;
        ai.seePlayer = false;
        ai.startAttack = false;
        ai.attackingPlayer = false;
        ai.GrannyGonnaSmack = false;
        ai.playerGetCaught = false;
        agent.speed = Mathf.Clamp(savedSpeed > 0f ? savedSpeed : 6.8f, 5.8f, 8.8f);
        agent.stoppingDistance = 0.2f;

        Vector3 gPos = grannyGo.transform.position;
        Vector2 deltaXZ = new Vector2(gPos.x - pPos.x, gPos.z - pPos.z);
        float horizDist = deltaXZ.magnitude;
        float curDeg = Mathf.Atan2(deltaXZ.y, deltaXZ.x) * Mathf.Rad2Deg;

        if (!inOrbitPhase)
        {
            if (horizDist <= OrbitApproachThreshold && Mathf.Abs(gPos.y - pPos.y) < 3.2f)
            {
                inOrbitPhase = true;
                prevAngleDeg = curDeg;
                accumulatedDeg = 0f;
                orbitWaypointTimer = 0f;
                Log?.Invoke("[IdleCircle] Citlali reached orbit ring (dist=" + horizDist.ToString("F2") + ") -> starting 3 laps.");
            }
            else
            {
                orbitWaypointTimer -= dt;
                if (orbitWaypointTimer <= 0f)
                {
                    orbitWaypointTimer = 0.35f;
                    if (SampleOrbitPoint(pPos, curDeg, out Vector3 approachPt))
                        agent.SetDestination(approachPt);
                    else
                        agent.SetDestination(pPos);
                }
            }
            return;
        }

        // Orbit phase: accumulate revolutions & continuously step waypoint 42 deg ahead along the circle
        if (horizDist >= 0.9f && horizDist < 11.5f && Mathf.Abs(gPos.y - pPos.y) < 3.5f)
        {
            float dAng = Mathf.DeltaAngle(prevAngleDeg, curDeg);
            // Ignore wild single-frame jumps if player/granny passes dead-center; count actual walked arc
            if (Mathf.Abs(dAng) < 65f && agent.velocity.sqrMagnitude > 0.25f)
                accumulatedDeg += Mathf.Abs(dAng);
            prevAngleDeg = curDeg;
        }

        orbitWaypointTimer -= dt;
        if (orbitWaypointTimer <= 0f || agent.remainingDistance < 1.35f)
        {
            orbitWaypointTimer = 0.20f;
            float nextDeg = curDeg + 42f;
            if (!SampleOrbitPoint(pPos, nextDeg, out Vector3 wp))
                SampleOrbitPoint(pPos, curDeg + 75f, out wp);
            agent.SetDestination(wp);
        }

        if (Mathf.Abs(accumulatedDeg) >= RequiredTotalDegrees)
        {
            Log?.Invoke("[IdleCircle] Citlali completed 3 full laps (" + accumulatedDeg.ToString("F0") + " deg) -> unlocking 'are you here?'!");
            unlockedThisRun = true;
            RestoreAiIfNeeded();
            graceTimer = PostUnlockGraceSeconds;
            MiSideAchievements.UnlockAreYouHere();
        }
    }

    internal static void Release()
    {
        ResetRunState();
        sceneHandle = int.MinValue;
    }
}
