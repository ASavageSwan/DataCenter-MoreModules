using DataCenter_MoreModules;
using HarmonyLib;
using Il2Cpp;
using Il2CppTMPro;
using MelonLoader;
using UnityEngine;
using UnityEngine.UI;

namespace DataCenter_MoreModules.Patches;

[HarmonyPatch(typeof(ComputerShop), nameof(ComputerShop.ButtonShopScreen))]
public class AddBulkBoxToShop : BulkBoxBase
{
    public static void Postfix(ComputerShop __instance)
    {
        GameObject parent = __instance.shopItemParent;
        if (parent == null || __instance.shopItems == null) return;

        // Place the bulk boxes into the "SFPs" category: new rows right after the row holding the
        // vanilla SFP boxes (and after the "HL FasterQSFP n" rows of FasterQSFPModules, if present).
        // Fall back to the "HL Mods" section when the SFP row cannot be found.
        List<Transform> rows = EnsureSfpRows(__instance);
        Transform fallbackContainer = null;
        if (rows.Count == 0)
        {
            fallbackContainer = FindChildByName(parent.transform, "HL Mods") ?? parent.transform;
            MelonLogger.Warning("[BulkBox] SFP shop row not found - using the Mods section.");
        }

        int cardsAddedThisTime = 0;

        for (int configIndex = 0; configIndex < BoxConfigs.Count; configIndex++)
        {
            var config = BoxConfigs[configIndex];
            string uniqueCardName = $"ShopCard_Bulk_{config.OriginalID}_{config.Quantity}";

            Transform targetContainer = rows.Count > 0
                ? rows[Mathf.Min(configIndex / ItemsPerRow(rows[0]), rows.Count - 1)]
                : fallbackContainer;

            if (FindChildByName(parent.transform, uniqueCardName) != null) continue;

            ShopItem templateItem = FindVanillaSfpBoxItem(__instance, config.OriginalID);
            if (templateItem == null) continue;

            GameObject card = UnityEngine.Object.Instantiate(templateItem.gameObject, targetContainer, false);
            card.name = uniqueCardName;

            var si = card.GetComponent<ShopItem>();
            if (si != null) UnityEngine.Object.DestroyImmediate(si);

            foreach (var txt in card.GetComponentsInChildren<TextMeshProUGUI>(true))
            {
                string n = txt.name.ToLower();
                if (n == "textprice") txt.text = $"{config.BulkPrice} $";
                else if (n == "text") txt.text = config.BulkName;
            }

            foreach (var img in card.GetComponentsInChildren<Image>(true))
            {
                string n = img.name.ToLower();
                if (n == "bcg") 
                {
                    img.color = new Color(0.7f, 0.8f, 1.0f);
                }
                else if (n == "image" && templateItem.shopItemSO?.sprite != null) 
                {
                    img.sprite = templateItem.shopItemSO.sprite;
                    img.color = Color.white;
                }
            }

            var btnExt = card.GetComponentInChildren<ButtonExtended>(true);
            if (btnExt != null)
            {
                btnExt.onClick.RemoveAllListeners();
                btnExt.interactable = true;

                BulkConfig capturedConfig = config; 

                Action buyAction = () =>
                {
                    try
                    {
                        __instance.AddNewCartItem(
                            capturedConfig.OriginalID,
                            capturedConfig.BulkPrice,
                            templateItem.shopItemSO.itemType,
                            capturedConfig.BulkName,
                            new Il2CppSystem.Nullable<Color>()
                        );
                                
                        __instance.UpdateCartTotal();
                        MelonLogger.Msg($"[BulkBox] Added {capturedConfig.BulkName} to Cart!");
                    }
                    catch (Exception ex) { MelonLogger.Error($"[BulkBox] Cart Error: {ex}"); }
                };
                        
                btnExt.onClick.AddListener(
                    Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<UnityEngine.Events.UnityAction>(buyAction));
            }

            if (templateItem.buttonExtended != null)
            {
                templateItem.buttonExtended.onClick.RemoveAllListeners();
                ShopItem capOrig = templateItem;
                System.Action restore = () => capOrig.ButtonBuyItem();
                templateItem.buttonExtended.onClick.AddListener(
                    Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<UnityEngine.Events.UnityAction>(restore));
            }
            card.SetActive(true);
            cardsAddedThisTime++;
        }

        // Do NOT disable ContentSizeFitters or hard-code the content height here.
        // Since game v1.1.9 the shop grows dynamically with the number of items; turning the
        // fitters off froze the content height, so the scrollbar ended before the last items.
        // Instead, let Unity's layout system recalculate the sizes (now and once more next frame).
        var containers = rows.Count > 0 ? rows : new List<Transform> { fallbackContainer };
        foreach (var c in containers) RefreshShopLayout(parent, c);
        MelonCoroutines.Start(RefreshShopLayoutNextFrame(parent, containers));
    }

    private static System.Collections.IEnumerator RefreshShopLayoutNextFrame(GameObject parent, List<Transform> containers)
    {
        yield return null;
        if (parent == null) yield break;
        foreach (var c in containers)
            if (c != null) RefreshShopLayout(parent, c);
    }

    private const string RowNamePrefix = "HL MoreModules ";
    private const string FasterQsfpRowPrefix = "HL FasterQSFP ";

    private static ShopItem FindVanillaSfpBoxItem(ComputerShop shop, int itemId)
    {
        foreach (var item in shop.shopItems)
        {
            if (item?.shopItemSO != null &&
                item.shopItemSO.itemType == PlayerManager.ObjectInHand.SFPBox &&
                item.shopItemSO.itemID == itemId)
                return item;
        }
        return null;
    }

    private static int ItemsPerRow(Transform row)
    {
        var grid = row != null ? row.GetComponent<GridLayoutGroup>() : null;
        if (grid != null && grid.constraint == GridLayoutGroup.Constraint.FixedColumnCount && grid.constraintCount > 0)
            return grid.constraintCount;
        return 4;
    }

    /// <summary>
    /// Returns the rows for the bulk boxes (created on first use), positioned right after the
    /// vanilla SFP box row and any FasterQSFPModules rows. Empty list if the SFP row is not found.
    /// </summary>
    private static List<Transform> EnsureSfpRows(ComputerShop shop)
    {
        var rows = new List<Transform>();

        Transform templateRow = null;
        foreach (var config in BoxConfigs)
        {
            var item = FindVanillaSfpBoxItem(shop, config.OriginalID);
            if (item != null && item.transform.parent != null)
            {
                templateRow = item.transform.parent;
                break;
            }
        }
        if (templateRow == null || templateRow.parent == null) return rows;

        Transform root = templateRow.parent;
        int rowCount = Mathf.CeilToInt(BoxConfigs.Count / (float)ItemsPerRow(templateRow));

        // Anchor = template row, or the last FasterQSFP row that directly follows it.
        Transform anchor = templateRow;
        for (int i = templateRow.GetSiblingIndex() + 1; i < root.childCount; i++)
        {
            Transform sibling = root.GetChild(i);
            if (!sibling.name.StartsWith(FasterQsfpRowPrefix)) break;
            anchor = sibling;
        }

        for (int i = 0; i < rowCount; i++)
        {
            string rowName = RowNamePrefix + (i + 1);
            Transform row = root.Find(rowName);
            if (row == null)
            {
                GameObject rowGo = UnityEngine.Object.Instantiate(templateRow.gameObject, root, false);
                rowGo.name = rowName;
                for (int c = rowGo.transform.childCount - 1; c >= 0; c--)
                {
                    Transform child = rowGo.transform.GetChild(c);
                    child.SetParent(null, false);
                    UnityEngine.Object.Destroy(child.gameObject);
                }
                row = rowGo.transform;
            }

            if (row.GetSiblingIndex() != anchor.GetSiblingIndex() + 1)
            {
                // Moving a row from above the anchor shifts the anchor up by one.
                int target = anchor.GetSiblingIndex() + 1;
                if (row.GetSiblingIndex() < target) target--;
                row.SetSiblingIndex(target);
            }
            row.gameObject.SetActive(true);
            rows.Add(row);
            anchor = row;
        }

        return rows;
    }

    private static void RefreshShopLayout(GameObject parent, Transform targetContainer)
    {
        try
        {
            ScrollRect sr = parent.GetComponentInParent<ScrollRect>();
            RectTransform contentRT = sr != null ? sr.content : null;

            // Re-enable fitters possibly disabled by older versions of this patch.
            EnableFitter(parent.transform);
            EnableFitter(targetContainer);
            if (contentRT != null) EnableFitter(contentRT);

            // Rebuild from the innermost container outwards so nested layout groups
            // (e.g. the "HL Mods" grid) report their new size to their parents.
            for (Transform t = targetContainer; t != null; t = t.parent)
            {
                var rt = t.GetComponent<RectTransform>();
                if (rt != null) LayoutRebuilder.ForceRebuildLayoutImmediate(rt);
                if (contentRT != null && t == contentRT.transform) break;
                if (contentRT == null && t == parent.transform) break;
            }

            if (contentRT == null) return;

            // Fallback: if the content is not driven by a ContentSizeFitter, make sure it is at least
            // tall enough to contain its lowest visible child.
            var fitter = contentRT.GetComponent<ContentSizeFitter>();
            if (fitter != null && fitter.enabled && fitter.verticalFit != ContentSizeFitter.FitMode.Unconstrained) return;

            float lowestY = contentRT.rect.yMin;
            var corners = new Vector3[4];
            foreach (var child in contentRT.GetComponentsInChildren<RectTransform>(false))
            {
                if (child == null || child == contentRT) continue;
                child.GetWorldCorners(corners);
                for (int i = 0; i < 4; i++)
                {
                    float y = contentRT.InverseTransformPoint(corners[i]).y;
                    if (y < lowestY) lowestY = y;
                }
            }
            float needed = contentRT.rect.yMax - lowestY;
            float missing = needed - contentRT.rect.height;
            if (missing > 0.5f)
            {
                Vector2 sd = contentRT.sizeDelta;
                sd.y += missing;
                contentRT.sizeDelta = sd;
            }
        }
        catch (Exception ex) { MelonLogger.Error($"[BulkBox] Shop layout refresh error: {ex}"); }
    }

    private static void EnableFitter(Transform t)
    {
        if (t == null) return;
        var csf = t.GetComponent<ContentSizeFitter>();
        if (csf != null && !csf.enabled) csf.enabled = true;
    }

    private static Transform FindChildByName(Transform root, string name)
    {
        for (int i = 0; i < root.childCount; i++)
        {
            Transform child = root.GetChild(i);
            if (child.name == name) return child;
            Transform found = FindChildByName(child, name);
            if (found != null) return found;
        }
        return null;
    }
}