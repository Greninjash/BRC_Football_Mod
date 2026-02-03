using System;
using UnityEngine;

public class GoalTriggerWatcher : MonoBehaviour
{
    public GoalTeam team;
    public event Action<GoalTeam, GoalTriggerWatcher> OnGoal;

    private bool locked;

    void OnTriggerEnter(Collider other)
    {
        if (locked) return;
        if (!other.gameObject.name.Contains("Football")) return;

        locked = true;
        Debug.Log($"[FOOTBALL] GOAL Team={team} Trigger={gameObject.name}");

        OnGoal?.Invoke(team, this);
    }

    public void Unlock()
    {
        locked = false;
    }
}