using System;
using System.Collections.Generic;
using Unity.BossRoom.Gameplay.GameplayObjects;
using UnityEngine;
using UnityEngine.Pool;
using Object = UnityEngine.Object;

namespace Unity.BossRoom.Gameplay.Actions
{
    public static class ActionFactory
    {
        private static Dictionary<ActionID, ObjectPool<Action>> s_ActionPools = new Dictionary<ActionID, ObjectPool<Action>>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_ActionPools = new Dictionary<ActionID, ObjectPool<Action>>();
            Application.quitting -= OnQuitting;
            Application.quitting += OnQuitting;
        }

        static void OnQuitting()
        {
            // Clear while play mode is still active. Unity's pool manager later calls
            // Clear again from edit mode, after play-mode objects are already gone.
            PurgePooledActions();
            foreach (var actionPool in s_ActionPools.Values)
            {
                actionPool.Dispose();
            }

            s_ActionPools.Clear();
        }

        static void DestroyPooledAction(Action action)
        {
            // ObjectPool.Clear runs from EditorApplication play-mode exit after edit mode
            // has already started. Destroy is illegal then, and these runtime instances
            // are already torn down with play mode.
            if (action == null || !Application.isPlaying)
            {
                return;
            }

            Object.Destroy(action);
        }

        private static ObjectPool<Action> GetActionPool(ActionID actionID)
        {
            if (!s_ActionPools.TryGetValue(actionID, out var actionPool))
            {
                actionPool = new ObjectPool<Action>(
                    createFunc: () => Object.Instantiate(GameDataSource.Instance.GetActionPrototypeByID(actionID)),
                    actionOnRelease: action => action.Reset(),
                    actionOnDestroy: DestroyPooledAction);

                s_ActionPools.Add(actionID, actionPool);
            }

            return actionPool;
        }


        /// <summary>
        /// Factory method that creates Actions from their request data.
        /// </summary>
        /// <param name="data">the data to instantiate this skill from. </param>
        /// <returns>the newly created action. </returns>
        public static Action CreateActionFromData(ref ActionRequestData data)
        {
            var ret = GetActionPool(data.ActionID).Get();
            ret.Initialize(ref data);
            return ret;
        }

        public static void ReturnAction(Action action)
        {
            var pool = GetActionPool(action.ActionID);
            pool.Release(action);
        }

        public static void PurgePooledActions()
        {
            foreach (var actionPool in s_ActionPools.Values)
            {
                actionPool.Clear();
            }
        }
    }
}
