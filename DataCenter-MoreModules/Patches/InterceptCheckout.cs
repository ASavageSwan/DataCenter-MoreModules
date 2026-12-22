using DataCenter_MoreModules;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace DataCenter_MoreModules.Patches;

[HarmonyPatch(typeof(ComputerShop), nameof(ComputerShop.ButtonCheckOut))]
public class InterceptCheckout : BulkBoxBase
{
    // Instance IDs of SFP boxes that already existed when the order was placed.
    // Only boxes spawned after checkout are eligible for the bulk upgrade, otherwise
    // an old (possibly empty) box lying around could be upgraded instead of the delivered one.
    private static readonly HashSet<int> PreExistingBoxIds = new HashSet<int>();
    private static readonly HashSet<int> UpgradedBoxIds = new HashSet<int>();
    private static bool _scannerRunning;

    private const float ScanInterval = 1.5f;
    private const int MaxScansWithoutProgress = 40; // ~60 s

    public static void Prefix(ComputerShop __instance)
    {
        if (__instance.cartUIItems == null) return;

        int totalNewOrders = 0;

        foreach (var cartItem in __instance.cartUIItems)
        {
            if (cartItem == null) continue;

            foreach (var config in BoxConfigs)
            {
                if (cartItem.itemID == config.OriginalID && cartItem.itemName == config.BulkName)
                {
                    if (!PendingBoxesByName.ContainsKey(config.BulkName)) PendingBoxesByName[config.BulkName] = 0;

                    PendingBoxesByName[config.BulkName] += cartItem.Quantity;
                    totalNewOrders += cartItem.Quantity;
                    MelonLogger.Msg($"[BulkBox] Ordered {cartItem.Quantity}x of {config.BulkName}");
                }
            }
        }

        if (totalNewOrders <= 0) return;

        // Snapshot existing boxes only when no scan is in progress; boxes from a previous
        // order that are still waiting must stay eligible.
        if (!_scannerRunning)
        {
            PreExistingBoxIds.Clear();
            foreach (var box in UnityEngine.Object.FindObjectsOfType<SFPBox>(true))
            {
                if (box != null) PreExistingBoxIds.Add(box.GetInstanceID());
            }
            MelonLogger.Msg($"[BulkBox] {PreExistingBoxIds.Count} existing SFP boxes ignored for the upgrade.");
            _scannerRunning = true;
            MelonCoroutines.Start(DeliveryScannerRoutine());
        }
    }

    private static bool AnyPending()
    {
        foreach (var count in PendingBoxesByName.Values)
            if (count > 0) return true;
        return false;
    }

    private static bool IsFull(SFPBox box)
    {
        var used = box.usedPositions;
        if (used == null || used.Length == 0) return false;
        for (int i = 0; i < used.Length; i++)
            if (used[i] == 0) return false;
        return true;
    }

    private static string Describe(SFPBox box)
    {
        var used = box.usedPositions;
        string usedStr = used == null ? "null" : string.Join(",", Enumerable.Range(0, used.Length).Select(i => used[i]));
        return $"'{box.gameObject.name}' (id={box.GetInstanceID()}, sfpBoxType={box.sfpBoxType}, " +
               $"slots={box.sfpPositions?.Length ?? 0}, used=[{usedStr}])";
    }

    private static System.Collections.IEnumerator DeliveryScannerRoutine()
    {
        int scansWithoutProgress = 0;
        var reportedNotFull = new HashSet<int>();

        while (AnyPending() && scansWithoutProgress < MaxScansWithoutProgress)
        {
            yield return new WaitForSeconds(ScanInterval);
            scansWithoutProgress++;

            foreach (var box in UnityEngine.Object.FindObjectsOfType<SFPBox>())
            {
                if (box == null || !box.gameObject.activeInHierarchy) continue;

                int id = box.GetInstanceID();
                if (PreExistingBoxIds.Contains(id) || UpgradedBoxIds.Contains(id)) continue;
                if (box.sfpPositions == null || box.sfpPositions.Length == 0) continue;

                string lowerName = box.gameObject.name.ToLower();

                foreach (var config in BoxConfigs)
                {
                    if (!PendingBoxesByName.TryGetValue(config.BulkName, out int pending) || pending <= 0) continue;
                    if (!lowerName.Contains(config.PrefabKeyword)) continue;

                    // A freshly delivered box is full; wait until the game has filled it,
                    // otherwise the extra slots would be created as empty.
                    if (!IsFull(box))
                    {
                        if (reportedNotFull.Add(id))
                            MelonLogger.Msg($"[BulkBox] Candidate box not full yet, waiting: {Describe(box)}");
                        break;
                    }

                    MelonLogger.Msg($"[BulkBox] Upgrading {Describe(box)} to {config.Quantity} modules");
                    MoreModules.UpgradeToBulkBox(box, config.Quantity);
                    MelonLogger.Msg($"[BulkBox] Result: {Describe(box)}");

                    UpgradedBoxIds.Add(id);
                    PendingBoxesByName[config.BulkName] = pending - 1;
                    scansWithoutProgress = 0;
                    break;
                }
            }
        }

        if (AnyPending())
        {
            foreach (var kv in PendingBoxesByName.Where(kv => kv.Value > 0).ToList())
            {
                MelonLogger.Warning($"[BulkBox] Gave up waiting for {kv.Value}x '{kv.Key}' – no matching new box found.");
                PendingBoxesByName[kv.Key] = 0;
            }
            foreach (var box in UnityEngine.Object.FindObjectsOfType<SFPBox>())
            {
                if (box != null && !PreExistingBoxIds.Contains(box.GetInstanceID()))
                    MelonLogger.Msg($"[BulkBox] New box seen: {Describe(box)}");
            }
        }

        _scannerRunning = false;
    }
}
