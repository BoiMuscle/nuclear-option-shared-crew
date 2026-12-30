using System;
using System.Diagnostics;
using System.IO;
using BepInEx;
using NuclearOption.Networking;
using UnityEngine;
using UnityEngine.SceneManagement;

[BepInPlugin("sharedcrew.tests.process", "Shared Crew process observer", "1.0.0")]
public sealed class ProcessProbe : BaseUnityPlugin
{
    private string samples;
    private int processId;
    private float next;

    private void Start()
    {
        string root = Directory.GetParent(Application.dataPath).FullName;
        string role = File.ReadAllText(Path.Combine(root, "SharedCrew.DualRole.txt")).Trim();
        string evidence = File.ReadAllText(Path.Combine(root, "SharedCrew.DualSession.txt")).Trim();
        samples = Path.Combine(evidence, role, "frames.tsv");
        processId = Process.GetCurrentProcess().Id;
        File.WriteAllText(samples, "UTC\tPID\tframe\tscene\tgameState\tfactionJoined\tlocalAircraft\n");
        Application.runInBackground = true;
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = 30;
    }

    private void Update()
    {
        if (Time.realtimeSinceStartup < next) return;
        next = Time.realtimeSinceStartup + 1;
        if (QualitySettings.vSyncCount != 0) QualitySettings.vSyncCount = 0;
        if (Application.targetFrameRate != 30) Application.targetFrameRate = 30;
        Aircraft aircraft;
        Player player;
        bool joined = GameManager.GetLocalPlayer(out player) && player && player.HQ;
        string plane = GameManager.GetLocalAircraft(out aircraft) && aircraft && aircraft.definition
            ? aircraft.definition.unitName : "-";
        File.AppendAllText(samples, string.Join("\t", new[] {
            DateTime.UtcNow.ToString("O"), processId.ToString(), Time.frameCount.ToString(),
            SceneManager.GetActiveScene().name, GameManager.gameState.ToString(), joined.ToString(), plane
        }) + "\n");
    }
}
