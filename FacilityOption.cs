using System;
using System.IO;
using DoomLoader.Doom;
using Footlong;
using Footlong.Content;
using HarmonyLib;
using TubeKit;
using UnityEngine;

namespace DoomLoader
{
    /// <summary>
    /// Doom on the Hub's Facility panel: a row beside the game's campaign (a TubeKit campaign, which has to name a Facility
    /// level) whose lever sends the grinder to the Doom level instead of starting a Facility run. No run is started, so
    /// nothing is paid, saved or counted. While that works, the sandbox panel doesn't list Doom as well.
    /// </summary>
    public partial class Plugin
    {
        private static Plugin _self;
        private CampaignHandle _campaign;
        private Feature _facility;

        private bool OnFacilityPanel { get { return _facility != null && _facility.IsAvailable && _campaign != null && _campaign.Status.IsAvailable; } }

        private void AddFacilityOption()
        {
            _self = this;
            _facility = _mod.TryPatch("Doom on the Facility panel", h =>
            {
                var go = AccessTools.Method(typeof(FacilityPanel), "GoToFacility", new[] { typeof(FacilityRun.Config), typeof(FacilityGameMode) });
                if (go == null || GrinderField == null) throw new MissingMethodException("FacilityPanel.GoToFacility(config, mode)");
                var tile = AccessTools.Method(typeof(SandboxGridItem), "SetScene");
                if (tile == null) throw new MissingMethodException("SandboxGridItem.SetScene");
                h.Patch(go, prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeGoToFacility)));
                h.Patch(tile, postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterSetScene)));
            });
            if (!_facility.IsAvailable) return; // the sandbox panel lists Doom then

            var c = new CampaignDefinition
            {
                Id = "Doom", // never change it
                Name = "Doom",
                Description = "Play your own Doom WAD.\nThe Doom settings page picks the map and skill.",
                BannerFile = Banner(),
            };
            c.Loadouts.Add(new CampaignLoadout { Id = "PistolStart", Name = "Pistol Start", Description = "What Doom gives you." });
            c.Stages.Add(new CampaignStage { Level = "FLevel_Bunker1_UpperReach", Label = "Doom" });
            _campaign = _mod.Campaigns.Add(c);
        }

        private static readonly System.Reflection.FieldInfo GrinderField = AccessTools.Field(typeof(FacilityPanel), "Grinder");

        /// <summary>The lever was pulled. Doom's row: the grinder takes the player to the Doom level, and no run starts.</summary>
        private static bool BeforeGoToFacility(FacilityPanel __instance, FacilityRun.Config config)
        {
            try
            {
                if (_self == null || _self._campaign == null || config == null || config.campaign.IsEmpty || config.campaign.RefId != _self._campaign.ContentId) return true;
            }
            catch (Exception ex) { _self._mod.Log.Exception("Reading the Facility panel's pick", ex); return true; }
            try
            {
                var grinder = GrinderField.GetValue(__instance) as SosigGrinder;
                var scene = ExternalReference<SceneDef>.Create(_self._doomLevel.ContentId);
                var def = scene.GetAsset();
                if (grinder == null || def == null || !_self._doomLevel.Status.IsAvailable) { _self._mod.Log.Error("Doom can't start: " + (grinder == null ? "the Facility panel has no grinder" : _self._doomLevel.Status.ToString()) + "."); return false; }
                if (grinder.Grinding) return false;
                grinder.sceneToLoad = scene;
                grinder.keepPlayerStateOnSceneLoad = def.GameMode.KeepPlayerStateFromHub;
                grinder.GrindPlayer();
                _self._mod.Log.Info("Doom picked on the Facility panel.");
            }
            catch (Exception ex) { _self._mod.Log.Exception("Starting Doom from the Facility panel", ex); }
            return false; // never the Facility level that stands in for it
        }

        private static void AfterSetScene(SandboxGridItem __instance, SceneDef sceneDef)
        {
            try
            {
                if (_self != null && _self._doomLevel != null && sceneDef != null && sceneDef.RefId.RefId == _self._doomLevel.ContentId && _self.OnFacilityPanel)
                    __instance.gameObject.SetActive(false);
            }
            catch (Exception ex) { _self._mod.Log.Debug("Hiding the sandbox tile: " + ex.Message); }
        }

        /// <summary>The row's picture, 1024 x 228: a band of the WAD's own TITLEPIC, darkened under the text. Made in the
        /// player's cache folder from the player's WAD; nothing shipped. Null: TubeKit's plain banner.</summary>
        private string Banner()
        {
            try
            {
                if (!EnsureWad()) return null;
                var data = _wad.Read("TITLEPIC");
                var img = data != null ? DoomTextures.DecodePicture(data) : null;
                if (img == null) return null;
                var src = img.ToRgbaBottomUp(_palette, 0);
                const int w = 1024, h = 228;
                int band = Mathf.Min(img.Height, Mathf.RoundToInt(img.Width * (float)h / w / 1.2f)); // Doom's pixels are 1.2 times as tall as wide
                int from = Mathf.Clamp(Mathf.RoundToInt(img.Height * 0.72f) - band / 2, 0, img.Height - band); // the title is in the upper part
                var px = new Color32[w * h];
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int o = ((from + y * band / h) * img.Width + x * img.Width / w) * 4;
                        float k = Mathf.Lerp(0.3f, 0.85f, x / (float)w);
                        px[y * w + x] = new Color32((byte)(src[o] * k), (byte)(src[o + 1] * k), (byte)(src[o + 2] * k), 255);
                    }
                var tex = new Texture2D(w, h, UnityEngine.TextureFormat.RGBA32, false);
                tex.SetPixels32(px);
                var file = Path.Combine(_mod.Paths.EnsureCacheFolder(), "banner.png");
                File.WriteAllBytes(file, tex.EncodeToPNG());
                Destroy(tex);
                return file;
            }
            catch (Exception ex) { _mod.Log.Debug("No banner from TITLEPIC: " + ex.Message); return null; }
        }
    }
}
