using System;
using UnityEngine;
using UnityEngine.UI;

namespace YxDrawPredict
{
    /// <summary>
    /// Draws a crisp, tight-fitting luminous golden-jade frame around a hand card.
    /// Zero per-frame CanvasGroup/alpha updates (zero Canvas rebuilds, zero FPS impact).
    /// </summary>
    public static class CardHalo
    {
        const string HaloName = "YxHalo_pred";

        static readonly Vector3[] Corners = new Vector3[4];
        static readonly Color OuterGlowColor = new Color(1.00f, 0.76f, 0.20f, 0.34f);
        static readonly Color MidGlowColor   = new Color(0.42f, 0.96f, 0.84f, 0.68f);
        static readonly Color CoreRimColor   = new Color(1.00f, 0.96f, 0.68f, 0.96f);

        static Transform FindChildRecursive(Transform root, string targetName, int depth)
        {
            if (root == null || depth > 5) return null;
            for (int i = 0; i < root.childCount; i++)
            {
                Transform c = root.GetChild(i);
                if (c == null) continue;
                if (c.name == targetName) return c;
                Transform nested = FindChildRecursive(c, targetName, depth + 1);
                if (nested != null) return nested;
            }
            return null;
        }

        static RectTransform ResolveCardBody(RectTransform movableRt)
        {
            if (movableRt == null) return null;
            Transform sectBg = FindChildRecursive(movableRt, "SectBG", 0);
            if (sectBg != null)
            {
                var rt = sectBg as RectTransform;
                if (rt != null) return rt;
            }
            Transform face = FindChildRecursive(movableRt, "CardFace", 0);
            if (face != null)
            {
                var rt = face as RectTransform;
                if (rt != null) return rt;
            }
            return movableRt;
        }

        static void AddBar(Transform parent, string name, Vector2 anchorMin, Vector2 anchorMax,
                           Vector2 offsetMin, Vector2 offsetMax, Color color)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent(typeof(RectTransform)) as RectTransform;
            if (rt == null) throw new InvalidOperationException("Halo RectTransform");
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.offsetMin = offsetMin;
            rt.offsetMax = offsetMax;
            var img = go.AddComponent(typeof(Image)) as Image;
            if (img == null) throw new InvalidOperationException("Halo Image");
            img.color = color;
            img.raycastTarget = false;
        }

        static void AddRingLayer(Transform parent, string prefix, float outset, float thickness, Color color)
        {
            float inner = outset - thickness;
            AddBar(parent, prefix + "_T",
                new Vector2(0f, 1f), new Vector2(1f, 1f),
                new Vector2(-outset, inner), new Vector2(outset, outset), color);
            AddBar(parent, prefix + "_B",
                new Vector2(0f, 0f), new Vector2(1f, 0f),
                new Vector2(-outset, -outset), new Vector2(outset, -inner), color);
            AddBar(parent, prefix + "_L",
                new Vector2(0f, 0f), new Vector2(0f, 1f),
                new Vector2(-outset, -inner), new Vector2(-inner, inner), color);
            AddBar(parent, prefix + "_R",
                new Vector2(1f, 0f), new Vector2(1f, 1f),
                new Vector2(inner, -inner), new Vector2(outset, inner), color);
        }

        static void FitToBody(RectTransform haloRt, RectTransform cardRt, RectTransform body)
        {
            if (body != null && body != cardRt)
            {
                body.GetWorldCorners(Corners);
                Vector3 bl = cardRt.InverseTransformPoint(Corners[0]);
                Vector3 tr = cardRt.InverseTransformPoint(Corners[2]);
                float w = Mathf.Abs(tr.x - bl.x);
                float h = Mathf.Abs(tr.y - bl.y);
                if (w > 20f && h > 20f)
                {
                    Vector2 center = cardRt.rect.center;
                    Vector2 pos = new Vector2((bl.x + tr.x) * 0.5f - center.x,
                                              (bl.y + tr.y) * 0.5f - center.y);
                    Vector2 size = new Vector2(w, h);
                    if (Mathf.Abs(haloRt.anchorMin.x - 0.5f) > 0.01f || Mathf.Abs(haloRt.anchorMax.x - 0.5f) > 0.01f)
                    {
                        haloRt.anchorMin = new Vector2(0.5f, 0.5f);
                        haloRt.anchorMax = new Vector2(0.5f, 0.5f);
                        haloRt.pivot = new Vector2(0.5f, 0.5f);
                    }
                    if (Mathf.Abs(haloRt.anchoredPosition.x - pos.x) > 0.5f || Mathf.Abs(haloRt.anchoredPosition.y - pos.y) > 0.5f)
                        haloRt.anchoredPosition = pos;
                    if (Mathf.Abs(haloRt.sizeDelta.x - size.x) > 0.5f || Mathf.Abs(haloRt.sizeDelta.y - size.y) > 0.5f)
                        haloRt.sizeDelta = size;
                    return;
                }
            }
            if (haloRt.anchorMin != Vector2.zero || haloRt.anchorMax != Vector2.one)
            {
                haloRt.anchorMin = Vector2.zero;
                haloRt.anchorMax = Vector2.one;
                haloRt.offsetMin = Vector2.zero;
                haloRt.offsetMax = Vector2.zero;
            }
        }

        public static void EnsureHalo(RectTransform cardRt)
        {
            try
            {
                if (cardRt == null) return;
                Transform existing = cardRt.Find(HaloName);
                if (existing != null && existing.gameObject.activeSelf && existing.childCount == 12)
                {
                    var existingRt = existing as RectTransform;
                    if (existingRt != null) FitToBody(existingRt, cardRt, ResolveCardBody(cardRt));
                    if (existing.GetSiblingIndex() != cardRt.childCount - 1) existing.SetAsLastSibling();
                    return;
                }
                if (existing != null) ClearHalo(cardRt);

                RectTransform body = ResolveCardBody(cardRt);
                var root = new GameObject(HaloName);
                root.transform.SetParent(cardRt, false);
                var rt = root.AddComponent(typeof(RectTransform)) as RectTransform;
                if (rt == null) { ClearHalo(cardRt); return; }
                FitToBody(rt, cardRt, body);

                AddRingLayer(root.transform, "O", 5.5f, 4.0f, OuterGlowColor);
                AddRingLayer(root.transform, "M", 3.0f, 2.5f, MidGlowColor);
                AddRingLayer(root.transform, "C", 1.2f, 2.0f, CoreRimColor);

                var cg = root.AddComponent(typeof(CanvasGroup)) as CanvasGroup;
                if (cg == null) { ClearHalo(cardRt); return; }
                cg.blocksRaycasts = false;
                cg.interactable = false;
                cg.alpha = 0.92f;
                root.transform.SetAsLastSibling();
            }
            catch (Exception) { ClearHalo(cardRt); }
        }

        public static void ClearHalo(RectTransform cardRt)
        {
            try
            {
                if (cardRt == null || cardRt.Find(HaloName) == null) return;
                for (int i = cardRt.childCount - 1; i >= 0; i--)
                {
                    Transform sib = cardRt.GetChild(i);
                    if (sib != null && sib.name == HaloName)
                    {
                        // Destroy is deferred until end-of-frame; stop rendering
                        // immediately and do not let Find reuse a doomed object.
                        sib.gameObject.SetActive(false);
                        sib.name = HaloName + "_retired";
                        UnityEngine.Object.Destroy(sib.gameObject);
                    }
                }
            }
            catch (Exception) { }
        }
    }
}
