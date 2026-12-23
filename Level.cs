using System;
using System.Collections;
using System.IO;
using BepInEx.Configuration;
using DoomLoader.Doom;
using DoomLoader.Unity;
using TubeKit;
using UnityEngine;

namespace DoomLoader
{
    /// <summary>
    /// Doom as a level of its own (TubeKit), built from the player's WAD while the view is black. TubeKit loads the Indoor
    /// Range as the base and strips it; what is left is a black box (BlackBox). The Facility panel leads here
    /// (FacilityOption.cs).
    /// </summary>
    public partial class Plugin
    {
        /// <summary>Where the map is built in the Doom level: near the origin, above the black box.</summary>
        private static readonly Vector3 LevelOrigin = new Vector3(0f, 100f, 0f);

        private LevelHandle _doomLevel;
        private Transform _levelParent;
        private BlackBox _blackBox;
        private Sprite _titlePic;
        private string _titlePicKey;

        /// <summary>The player is in the Doom level (also while it is being built), not in some other scene.</summary>
        private bool InDoomLevel { get { return _doomLevel != null && _doomLevel.IsCurrent; } }

        private void AddDoomLevel()
        {
            _doomLevel = _mod.Levels.Add(new LevelDefinition
            {
                Id = "Doom", // never change it: saves name the level by it
                Name = "Doom",
                DrawDistance = 1500f,
                Sound = new LevelSound { Ambience = "None" },
                Build = BuildDoomLevel,
                OnLeaving = _ => { Unload(); if (_blackBox != null) _blackBox.Leave(); _blackBox = null; },
            });
            DescribeLevel();
        }

        /// <summary>The tile's text and picture follow the chosen WAD and map.</summary>
        private void DescribeLevel()
        {
            if (_doomLevel == null) return;
            bool found = File.Exists(WadPath);
            string pwad = _pwadPath.Value.Trim();
            string wad = Path.GetFileName(WadPath) + (pwad.Length > 0 ? " + " + Path.GetFileName(pwad) : "");
            var d = _doomLevel.Definition;
            d.GridDescription = found ? wad + ", " + _mapName.Value.ToUpperInvariant() : "No WAD found";
            d.Description = found
                ? "Play " + _mapName.Value.ToUpperInvariant() + " of " + wad + ". Choose the map on the Doom page of the wrist menu's MODS tab, or in the VendO's settings."
                : "Put DOOM.WAD, DOOM2.WAD or a Freedoom WAD in " + DataFolder + ", then restart the game.";
            d.Thumbnail = found ? TitlePic() : null;
        }

        /// <summary>The WAD's own TITLEPIC (read from the player's WAD at run time; nothing shipped).</summary>
        private Sprite TitlePic()
        {
            try
            {
                if (!EnsureWad()) return null;
                if (_titlePic != null && _titlePicKey == WadKey()) return _titlePic;
                var data = _wad.Read("TITLEPIC");
                var img = data != null ? DoomTextures.DecodePicture(data) : null;
                if (img == null) return null;
                var tex = new Texture2D(img.Width, img.Height, UnityEngine.TextureFormat.RGBA32, false) { filterMode = UnityEngine.FilterMode.Point, wrapMode = UnityEngine.TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
                tex.LoadRawTextureData(img.ToRgbaBottomUp(_palette, 0));
                tex.Apply(false, true);
                _titlePic = Sprite.Create(tex, new Rect(0, 0, img.Width, img.Height), new Vector2(0.5f, 0.5f));
                _titlePic.hideFlags = HideFlags.HideAndDontSave;
                _titlePicKey = WadKey();
                return _titlePic;
            }
            catch (Exception ex) { _mod.Log.Debug("No TITLEPIC for the Doom level: " + ex.Message); return null; }
        }

        private IEnumerator BuildDoomLevel(LevelBuildContext ctx)
        {
            yield return null; // OnSceneLoaded clears the last scene's level first
            if (!EnsureWad()) { ctx.Fail("reading the WAD", "no WAD could be read. Put DOOM.WAD, DOOM2.WAD or a Freedoom WAD in " + DataFolder); yield break; }
            NewGame();
            _levelParent = ctx.Root;
            yield return BuildMap(_mapName.Value, ctx.SetSpawn);
            string why;
            _blackBox = new BlackBox(ctx.Root, ctx.Scene, ctx.HeadCamera, DoomLoader.Game.Rig.PickWalkLayer(out why));
        }
    }
}
