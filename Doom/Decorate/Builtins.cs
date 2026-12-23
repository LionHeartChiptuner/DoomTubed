namespace DoomLoader.Doom.Decorate
{
    /// <summary>
    /// The stock Doom actors as DECORATE (after GZDoom's definitions, which follow Doom's info.c): mods inherit from
    /// them and replace them, and anything a mod doesn't redefine still works the Doom way.
    /// </summary>
    public static class Builtins
    {
        public const string Source = @"
actor Actor native
{
  Health 1000 Radius 20 Height 16 Mass 100 Gravity 1 ReactionTime 8
  States
  {
  Spawn:
    TNT1 A -1
    Stop
  GenericFreezeDeath:
    ""####"" ""#"" 5
    ""####"" ""#"" 1 A_FreezeDeathChunks
    Wait
  GenericCrush:
    POL5 A -1
    Stop
  }
}
actor Inventory native { Inventory.MaxAmount 1 }
actor CustomInventory : Inventory native {}
actor FakeInventory : Inventory native {}
actor Ammo : Inventory native { Inventory.MaxAmount 999 }
actor BackpackItem : Inventory native {}
actor Health : Inventory native { Inventory.MaxAmount 0 }
actor HealthPickup : Inventory native {}
actor Armor : Inventory native {}
actor BasicArmor : Armor native {}
actor BasicArmorPickup : Armor native {}
actor BasicArmorBonus : Armor native {}
actor PowerupGiver : Inventory native {}
actor Powerup : Inventory native {}
actor Weapon : Inventory native {}
actor WeaponGiver : Weapon native {}
actor DoomWeapon : Weapon native {}
actor Key : Inventory native {}
actor PuzzleItem : Inventory native {}
actor MapRevealer : Inventory native {}
actor ScoreItem : Inventory native {}
actor PowerInvulnerable : Powerup native {}
actor PowerStrength : Powerup native {}
actor PowerInvisibility : Powerup native {}
actor PowerIronFeet : Powerup native {}
actor PowerLightAmp : Powerup native {}
actor PowerSpeed : Powerup native {}
actor PowerDamage : Powerup native {}
actor PowerProtection : Powerup native {}
actor PowerFlight : Powerup native {}
actor PowerTargeter : Powerup native {}
actor PowerFrightener : Powerup native {}
actor PowerTimeFreezer : Powerup native {}
actor PowerMorph : Powerup native {}
actor PowerHighJump : Powerup native {}
actor PowerDoubleFiringSpeed : Powerup native {}
actor PowerInfiniteAmmo : Powerup native {}
actor PlayerPawn native { Health 100 Radius 16 Height 56 Mass 100 Speed 1 +SOLID +SHOOTABLE +DROPOFF +PICKUP +NOTDMATCH +FRIENDLY +SLIDESONWALLS +CANPASS +CANPUSHWALLS +FLOORCLIP +WINDTHRUST +TELESTOMP }
actor DoomPlayer : PlayerPawn native {}
actor SwitchableDecoration native {}
actor SwitchingDecoration : SwitchableDecoration native {}
actor RandomSpawner native { +NOBLOCKMAP +NOSECTOR +NOGRAVITY }
actor SpecialSpot native {}
actor MapSpot native { +NOBLOCKMAP +NOSECTOR +NOGRAVITY +DONTSPLASH }
actor PatrolPoint native {}
actor FastProjectile native { Projectile }
actor PointLight native {}
actor DynamicLight native {}
actor ExplosiveBarrel native
{
  Health 20 Radius 10 Height 42 +SOLID +SHOOTABLE +NOBLOOD +ACTIVATEMCROSS +DONTGIB +NOICEDEATH +OLDRADIUSDMG
  DeathSound ""world/barrelx""
  States
  {
  Spawn:
    BAR1 AB 6
    Loop
  Death:
    BEXP A 5 Bright
    BEXP B 5 Bright A_Scream
    BEXP C 5 Bright
    BEXP D 5 Bright A_Explode
    BEXP E 10 Bright
    Stop
  }
}

actor BulletPuff native
{
  +NOBLOCKMAP +NOGRAVITY +ALLOWPARTICLES +RANDOMIZE
  RenderStyle Translucent Alpha 0.5
  States
  {
  Spawn:
    PUFF A 4 Bright
    PUFF B 4
  Melee:
    PUFF CD 4
    Stop
  }
}
actor Blood native
{
  Mass 5 +NOBLOCKMAP +NOTELEPORT +ALLOWPARTICLES
  States
  {
  Spawn:
    BLUD CBA 8
    Stop
  Spray:
    SPRY ABCDEF 3
    SPRY G 2
    Stop
  }
}
actor BloodSplatter native { Radius 2 Height 4 +NOBLOCKMAP +MISSILE +DROPOFF +NOTELEPORT +CANNOTPUSH States { Spawn: BLUD CBA 8 Stop Death: BLUD A 6 Stop } }
actor AxeBlood native { Radius 2 Height 4 +NOBLOCKMAP +NOGRAVITY +DROPOFF +NOTELEPORT +CANNOTPUSH States { Spawn: FAXE FGHIJ 3 Stop } }
actor TeleportFog native { +NOBLOCKMAP +NOTELEPORT +NOGRAVITY RenderStyle Add States { Spawn: TFOG ABABCDEFGHIJ 6 Bright Stop } }
actor ItemFog native { +NOBLOCKMAP +NOGRAVITY States { Spawn: IFOG ABABCDE 6 Bright Stop } }

actor DoomImpBall native
{
  Radius 6 Height 8 Speed 10 FastSpeed 20 Damage 3 Projectile +RANDOMIZE +ZDOOMTRANS
  RenderStyle Add Alpha 1
  SeeSound ""imp/attack"" DeathSound ""imp/shotx""
  States
  {
  Spawn:
    BAL1 AB 4 Bright
    Loop
  Death:
    BAL1 CDE 6 Bright
    Stop
  }
}
actor CacodemonBall native
{
  Radius 6 Height 8 Speed 10 FastSpeed 20 Damage 5 Projectile +RANDOMIZE +ZDOOMTRANS
  RenderStyle Add Alpha 1
  SeeSound ""caco/attack"" DeathSound ""caco/shotx""
  States
  {
  Spawn:
    BAL2 AB 4 Bright
    Loop
  Death:
    BAL2 CDE 6 Bright
    Stop
  }
}
actor BaronBall native
{
  Radius 6 Height 16 Speed 15 FastSpeed 20 Damage 8 Projectile +RANDOMIZE +ZDOOMTRANS
  RenderStyle Add Alpha 1
  SeeSound ""baron/attack"" DeathSound ""baron/shotx""
  States
  {
  Spawn:
    BAL7 AB 4 Bright
    Loop
  Death:
    BAL7 CDE 6 Bright
    Stop
  }
}
actor ArachnotronPlasma native
{
  Radius 13 Height 8 Speed 25 Damage 5 Projectile +RANDOMIZE +ZDOOMTRANS
  RenderStyle Add Alpha 0.75
  SeeSound ""baby/attack"" DeathSound ""baby/shotx""
  States
  {
  Spawn:
    APLS AB 5 Bright
    Loop
  Death:
    APBX ABCDE 5 Bright
    Stop
  }
}
actor RevenantTracer native
{
  Radius 11 Height 8 Speed 10 Damage 10 Projectile +SEEKERMISSILE +RANDOMIZE +ZDOOMTRANS
  SeeSound ""skeleton/attack"" DeathSound ""skeleton/tracex""
  RenderStyle Add
  States
  {
  Spawn:
    FATB AB 2 Bright A_Tracer
    Loop
  Death:
    FBXP A 8 Bright
    FBXP BC 6 Bright
    Stop
  }
}
actor RevenantTracerSmoke native
{
  +NOBLOCKMAP +NOGRAVITY +NOTELEPORT RenderStyle Translucent Alpha 0.5
  States { Spawn: PUFF ABABC 4 Stop }
}
actor FatShot native
{
  Radius 6 Height 8 Speed 20 Damage 8 Projectile +RANDOMIZE +ZDOOMTRANS
  RenderStyle Add Alpha 1
  SeeSound ""fatso/attack"" DeathSound ""fatso/shotx""
  States
  {
  Spawn:
    MANF AB 4 Bright
    Loop
  Death:
    MISL B 8 Bright
    MISL C 6 Bright
    MISL D 4 Bright
    Stop
  }
}
actor Rocket native
{
  Radius 11 Height 8 Speed 20 Damage 20 Projectile +RANDOMIZE +DEHEXPLOSION +ROCKETTRAIL +ZDOOMTRANS
  SeeSound ""weapons/rocklf"" DeathSound ""weapons/rocklx""
  States
  {
  Spawn:
    MISL A 1 Bright
    Loop
  Death:
    MISL B 8 Bright A_Explode
    MISL C 6 Bright
    MISL D 4 Bright
    Stop
  }
}
actor PlasmaBall native
{
  Radius 13 Height 8 Speed 25 Damage 5 Projectile +RANDOMIZE +ZDOOMTRANS
  RenderStyle Add Alpha 0.75
  SeeSound ""weapons/plasmaf"" DeathSound ""weapons/plasmax""
  States
  {
  Spawn:
    PLSS AB 6 Bright
    Loop
  Death:
    PLSE ABCDE 4 Bright
    Stop
  }
}
actor PlasmaBall1 : PlasmaBall native {}
actor PlasmaBall2 : PlasmaBall1 native {}
actor ArchvileFire native
{
  +NOBLOCKMAP +NOGRAVITY +ZDOOMTRANS RenderStyle Add Alpha 1
  States
  {
  Spawn:
    FIRE A 2 Bright A_StartFire
    FIRE BAB 2 Bright A_Fire
    FIRE C 2 Bright A_FireCrackle
    FIRE BCBCDCDCDEDED 2 Bright A_Fire
    FIRE E 2 Bright A_FireCrackle
    FIRE FEFEFGHGHGH 2 Bright A_Fire
    Stop
  }
}
actor SpawnShot native
{
  Radius 6 Height 32 Speed 10 Damage 3 Projectile +NOCLIP -ACTIVATEPCROSS +RANDOMIZE
  SeeSound ""brain/spit""
  States { Spawn: BOSF A 3 Bright A_SpawnSound BOSF BCD 3 Bright A_SpawnFly Loop }
}
actor SpawnFire native
{
  Height 78 +NOBLOCKMAP +NOGRAVITY +ZDOOMTRANS RenderStyle Add
  States { Spawn: FIRE ABCDEFGH 4 Bright A_Fire Stop }
}

actor DeadMarine { States { Spawn: PLAY N -1 Stop } }
actor GibbedMarine { States { Spawn: PLAY W -1 Stop } }
actor GibbedMarineExtra : GibbedMarine {}
actor DeadZombieMan { States { Spawn: POSS L -1 Stop } }
actor DeadShotgunGuy { States { Spawn: SPOS L -1 Stop } }
actor DeadDoomImp { States { Spawn: TROO M -1 Stop } }
actor DeadDemon { States { Spawn: SARG N -1 Stop } }
actor DeadCacodemon { States { Spawn: HEAD L -1 Stop } }
actor DeadLostSoul { States { Spawn: TNT1 A -1 Stop } }
actor ZombieMan native
{
  Health 20 Radius 20 Height 56 Speed 8 PainChance 200 Monster +FLOORCLIP
  SeeSound ""grunt/sight"" AttackSound ""grunt/attack"" PainSound ""grunt/pain"" DeathSound ""grunt/death"" ActiveSound ""grunt/active""
  DropItem ""Clip""
  States
  {
  Spawn:
    POSS AB 10 A_Look
    Loop
  See:
    POSS AABBCCDD 4 A_Chase
    Loop
  Missile:
    POSS E 10 A_FaceTarget
    POSS F 8 A_PosAttack
    POSS E 8
    Goto See
  Pain:
    POSS G 3
    POSS G 3 A_Pain
    Goto See
  Death:
    POSS H 5
    POSS I 5 A_Scream
    POSS J 5 A_NoBlocking
    POSS K 5
    POSS L -1
    Stop
  XDeath:
    POSS M 5
    POSS N 5 A_XScream
    POSS O 5 A_NoBlocking
    POSS PQRST 5
    POSS U -1
    Stop
  Raise:
    POSS K 5
    POSS JIH 5
    Goto See
  }
}
actor ShotgunGuy native
{
  Health 30 Radius 20 Height 56 Mass 100 Speed 8 PainChance 170 Monster +FLOORCLIP
  SeeSound ""shotguy/sight"" AttackSound ""shotguy/attack"" PainSound ""shotguy/pain"" DeathSound ""shotguy/death"" ActiveSound ""shotguy/active""
  DropItem ""Shotgun""
  States
  {
  Spawn:
    SPOS AB 10 A_Look
    Loop
  See:
    SPOS AABBCCDD 3 A_Chase
    Loop
  Missile:
    SPOS E 10 A_FaceTarget
    SPOS F 10 Bright A_SposAttackUseAtkSound
    SPOS E 10
    Goto See
  Pain:
    SPOS G 3
    SPOS G 3 A_Pain
    Goto See
  Death:
    SPOS H 5
    SPOS I 5 A_Scream
    SPOS J 5 A_NoBlocking
    SPOS K 5
    SPOS L -1
    Stop
  XDeath:
    SPOS M 5
    SPOS N 5 A_XScream
    SPOS O 5 A_NoBlocking
    SPOS PQRST 5
    SPOS U -1
    Stop
  Raise:
    SPOS L 5
    SPOS KJIH 5
    Goto See
  }
}
actor ChaingunGuy native
{
  Health 70 Radius 20 Height 56 Mass 100 Speed 8 PainChance 170 Monster +FLOORCLIP
  SeeSound ""chainguy/sight"" AttackSound ""chainguy/attack"" PainSound ""chainguy/pain"" DeathSound ""chainguy/death"" ActiveSound ""chainguy/active""
  DropItem ""Chaingun""
  States
  {
  Spawn:
    CPOS AB 10 A_Look
    Loop
  See:
    CPOS AABBCCDD 3 A_Chase
    Loop
  Missile:
    CPOS E 10 A_FaceTarget
    CPOS FE 4 Bright A_CPosAttack
    CPOS F 1 A_CPosRefire
    Goto Missile+1
  Pain:
    CPOS G 3
    CPOS G 3 A_Pain
    Goto See
  Death:
    CPOS H 5
    CPOS I 5 A_Scream
    CPOS J 5 A_NoBlocking
    CPOS KLM 5
    CPOS N -1
    Stop
  XDeath:
    CPOS O 5
    CPOS P 5 A_XScream
    CPOS Q 5 A_NoBlocking
    CPOS RS 5
    CPOS T -1
    Stop
  Raise:
    CPOS N 5
    CPOS MLKJIH 5
    Goto See
  }
}
actor WolfensteinSS native
{
  Health 50 Radius 20 Height 56 Speed 8 PainChance 170 Monster +FLOORCLIP
  SeeSound ""wolfss/sight"" PainSound ""wolfss/pain"" DeathSound ""wolfss/death"" ActiveSound ""wolfss/active"" AttackSound ""wolfss/attack""
  DropItem ""Clip""
  States
  {
  Spawn:
    SSWV AB 10 A_Look
    Loop
  See:
    SSWV AABBCCDD 3 A_Chase
    Loop
  Missile:
    SSWV E 10 A_FaceTarget
    SSWV F 10 A_FaceTarget
    SSWV G 4 Bright A_CPosAttack
    SSWV F 6 A_FaceTarget
    SSWV G 4 Bright A_CPosAttack
    SSWV F 1 A_CPosRefire
    Goto Missile+1
  Pain:
    SSWV H 3
    SSWV H 3 A_Pain
    Goto See
  Death:
    SSWV I 5
    SSWV J 5 A_Scream
    SSWV K 5 A_NoBlocking
    SSWV L 5
    SSWV M -1
    Stop
  XDeath:
    SSWV N 5
    SSWV O 5 A_XScream
    SSWV P 5 A_NoBlocking
    SSWV QRSTU 5
    SSWV V -1
    Stop
  }
}
actor DoomImp native
{
  Health 60 Radius 20 Height 56 Mass 100 Speed 8 PainChance 200 Monster +FLOORCLIP
  SeeSound ""imp/sight"" PainSound ""imp/pain"" DeathSound ""imp/death"" ActiveSound ""imp/active""
  States
  {
  Spawn:
    TROO AB 10 A_Look
    Loop
  See:
    TROO AABBCCDD 3 A_Chase
    Loop
  Melee:
  Missile:
    TROO EF 8 A_FaceTarget
    TROO G 6 A_TroopAttack
    Goto See
  Pain:
    TROO H 2
    TROO H 2 A_Pain
    Goto See
  Death:
    TROO I 8
    TROO J 8 A_Scream
    TROO K 6
    TROO L 6 A_NoBlocking
    TROO M -1
    Stop
  XDeath:
    TROO N 5
    TROO O 5 A_XScream
    TROO P 5
    TROO Q 5 A_NoBlocking
    TROO RST 5
    TROO U -1
    Stop
  Raise:
    TROO ML 8
    TROO KJI 6
    Goto See
  }
}
actor Demon native
{
  Health 150 PainChance 180 Speed 10 Radius 30 Height 56 Mass 400 Monster +FLOORCLIP
  SeeSound ""demon/sight"" AttackSound ""demon/melee"" PainSound ""demon/pain"" DeathSound ""demon/death"" ActiveSound ""demon/active""
  States
  {
  Spawn:
    SARG AB 10 A_Look
    Loop
  See:
    SARG AABBCCDD 2 A_Chase
    Loop
  Melee:
    SARG EF 8 A_FaceTarget
    SARG G 8 A_SargAttack
    Goto See
  Pain:
    SARG H 2
    SARG H 2 A_Pain
    Goto See
  Death:
    SARG I 8
    SARG J 8 A_Scream
    SARG K 4
    SARG L 4 A_NoBlocking
    SARG M 4
    SARG N -1
    Stop
  Raise:
    SARG N 5
    SARG MLKJI 5
    Goto See
  }
}
actor Spectre : Demon native
{
  +SHADOW RenderStyle OptFuzzy Alpha 0.5
  SeeSound ""spectre/sight"" AttackSound ""spectre/melee"" PainSound ""spectre/pain"" DeathSound ""spectre/death"" ActiveSound ""spectre/active""
}
actor Cacodemon native
{
  Health 400 Radius 31 Height 56 Mass 400 Speed 8 PainChance 128 Monster +FLOAT +NOGRAVITY
  SeeSound ""caco/sight"" PainSound ""caco/pain"" DeathSound ""caco/death"" ActiveSound ""caco/active""
  States
  {
  Spawn:
    HEAD A 10 A_Look
    Loop
  See:
    HEAD A 3 A_Chase
    Loop
  Missile:
    HEAD B 5 A_FaceTarget
    HEAD C 5 A_FaceTarget
    HEAD D 5 Bright A_HeadAttack
    Goto See
  Pain:
    HEAD E 3
    HEAD E 3 A_Pain
    HEAD F 6
    Goto See
  Death:
    HEAD G 8
    HEAD H 8 A_Scream
    HEAD IJ 8
    HEAD K 8 A_NoBlocking
    HEAD L -1 A_SetFloorClip
    Stop
  Raise:
    HEAD L 8 A_UnSetFloorClip
    HEAD KJIHG 8
    Goto See
  }
}
actor BaronOfHell native
{
  Health 1000 Radius 24 Height 64 Mass 1000 Speed 8 PainChance 50 Monster +FLOORCLIP +BOSSDEATH
  SeeSound ""baron/sight"" PainSound ""baron/pain"" DeathSound ""baron/death"" ActiveSound ""baron/active""
  States
  {
  Spawn:
    BOSS AB 10 A_Look
    Loop
  See:
    BOSS AABBCCDD 3 A_Chase
    Loop
  Melee:
  Missile:
    BOSS EF 8 A_FaceTarget
    BOSS G 8 A_BruisAttack
    Goto See
  Pain:
    BOSS H 2
    BOSS H 2 A_Pain
    Goto See
  Death:
    BOSS I 8
    BOSS J 8 A_Scream
    BOSS K 8
    BOSS L 8 A_NoBlocking
    BOSS MN 8
    BOSS O -1 A_BossDeath
    Stop
  Raise:
    BOSS O 8
    BOSS NMLKJI 8
    Goto See
  }
}
actor HellKnight : BaronOfHell native
{
  Health 500 -BOSSDEATH
  SeeSound ""knight/sight"" ActiveSound ""knight/active"" PainSound ""knight/pain"" DeathSound ""knight/death""
  States
  {
  Spawn:
    BOS2 AB 10 A_Look
    Loop
  See:
    BOS2 AABBCCDD 3 A_Chase
    Loop
  Melee:
  Missile:
    BOS2 EF 8 A_FaceTarget
    BOS2 G 8 A_BruisAttack
    Goto See
  Pain:
    BOS2 H 2
    BOS2 H 2 A_Pain
    Goto See
  Death:
    BOS2 I 8
    BOS2 J 8 A_Scream
    BOS2 K 8
    BOS2 L 8 A_NoBlocking
    BOS2 MN 8
    BOS2 O -1
    Stop
  Raise:
    BOS2 O 8
    BOS2 NMLKJI 8
    Goto See
  }
}
actor LostSoul native
{
  Health 100 Radius 16 Height 56 Mass 50 Speed 8 Damage 3 PainChance 256 Monster
  +FLOAT +NOGRAVITY +MISSILEMORE +DONTFALL +NOICEDEATH -COUNTKILL
  AttackSound ""skull/melee"" PainSound ""skull/pain"" DeathSound ""skull/death"" ActiveSound ""skull/active""
  RenderStyle SoulTrans
  States
  {
  Spawn:
    SKUL AB 10 Bright A_Look
    Loop
  See:
    SKUL AB 6 Bright A_Chase
    Loop
  Missile:
    SKUL C 10 Bright A_FaceTarget
    SKUL D 4 Bright A_SkullAttack
    SKUL CD 4 Bright
    Goto Missile+2
  Pain:
    SKUL E 3 Bright
    SKUL E 3 Bright A_Pain
    Goto See
  Death:
    SKUL F 6 Bright
    SKUL G 6 Bright A_Scream
    SKUL H 6 Bright
    SKUL I 6 Bright A_NoBlocking
    SKUL J 6
    SKUL K 6
    Stop
  }
}
actor PainElemental native
{
  Health 400 Radius 31 Height 56 Mass 400 Speed 8 PainChance 128 Monster +FLOAT +NOGRAVITY
  SeeSound ""pain/sight"" PainSound ""pain/pain"" DeathSound ""pain/death"" ActiveSound ""pain/active""
  States
  {
  Spawn:
    PAIN A 10 A_Look
    Loop
  See:
    PAIN AABBCC 3 A_Chase
    Loop
  Missile:
    PAIN D 5 A_FaceTarget
    PAIN E 5 A_FaceTarget
    PAIN F 5 Bright A_FaceTarget
    PAIN F 0 Bright A_PainAttack
    Goto See
  Pain:
    PAIN G 6
    PAIN G 6 A_Pain
    Goto See
  Death:
    PAIN H 8 Bright
    PAIN I 8 Bright A_Scream
    PAIN JK 8 Bright
    PAIN L 8 Bright A_PainDie
    PAIN M 8 Bright
    Stop
  }
}
actor Revenant native
{
  Health 300 Radius 20 Height 56 Mass 500 Speed 10 PainChance 100 Monster +MISSILEMORE +FLOORCLIP
  SeeSound ""skeleton/sight"" PainSound ""skeleton/pain"" DeathSound ""skeleton/death"" ActiveSound ""skeleton/active"" MeleeSound ""skeleton/melee""
  States
  {
  Spawn:
    SKEL AB 10 A_Look
    Loop
  See:
    SKEL AABBCCDDEEFF 2 A_Chase
    Loop
  Melee:
    SKEL G 0 A_FaceTarget
    SKEL G 6 A_SkelWhoosh
    SKEL H 6 A_FaceTarget
    SKEL I 6 A_SkelFist
    Goto See
  Missile:
    SKEL J 0 Bright A_FaceTarget
    SKEL J 10 Bright A_FaceTarget
    SKEL K 10 A_SkelMissile
    SKEL K 10 A_FaceTarget
    Goto See
  Pain:
    SKEL L 5
    SKEL L 5 A_Pain
    Goto See
  Death:
    SKEL LM 7
    SKEL N 7 A_Scream
    SKEL O 7 A_NoBlocking
    SKEL P 7
    SKEL Q -1
    Stop
  Raise:
    SKEL Q 5
    SKEL PONML 5
    Goto See
  }
}
actor Fatso native
{
  Health 600 Radius 48 Height 64 Mass 1000 Speed 8 PainChance 80 Monster +FLOORCLIP +BOSSDEATH
  SeeSound ""fatso/sight"" PainSound ""fatso/pain"" DeathSound ""fatso/death"" ActiveSound ""fatso/active""
  States
  {
  Spawn:
    FATT AB 15 A_Look
    Loop
  See:
    FATT AABBCCDDEEFF 4 A_Chase
    Loop
  Missile:
    FATT G 20 A_FatRaise
    FATT H 10 Bright A_FatAttack1
    FATT IG 5 A_FaceTarget
    FATT H 10 Bright A_FatAttack2
    FATT IG 5 A_FaceTarget
    FATT H 10 Bright A_FatAttack3
    FATT IG 5 A_FaceTarget
    Goto See
  Pain:
    FATT J 3
    FATT J 3 A_Pain
    Goto See
  Death:
    FATT K 6
    FATT L 6 A_Scream
    FATT M 6 A_NoBlocking
    FATT NOPQRS 6
    FATT T -1 A_BossDeath
    Stop
  Raise:
    FATT R 5
    FATT QPONMLK 5
    Goto See
  }
}
actor Arachnotron native
{
  Health 500 Radius 64 Height 64 Mass 600 Speed 12 PainChance 128 Monster +FLOORCLIP +BOSSDEATH
  SeeSound ""baby/sight"" PainSound ""baby/pain"" DeathSound ""baby/death"" ActiveSound ""baby/active""
  States
  {
  Spawn:
    BSPI AB 10 A_Look
    Loop
  See:
    BSPI A 20
    BSPI A 3 A_BabyMetal
    BSPI ABBCC 3 A_Chase
    BSPI D 3 A_BabyMetal
    BSPI DEEFF 3 A_Chase
    Goto See+1
  Missile:
    BSPI A 20 Bright A_FaceTarget
    BSPI G 4 Bright A_BspiAttack
    BSPI H 4 Bright
    BSPI H 4 Bright A_SpidRefire
    Goto Missile+1
  Pain:
    BSPI I 3
    BSPI I 3 A_Pain
    Goto See+1
  Death:
    BSPI J 20 A_Scream
    BSPI K 7 A_NoBlocking
    BSPI LMNO 7
    BSPI P -1 A_BossDeath
    Stop
  Raise:
    BSPI P 5
    BSPI ONMLKJ 5
    Goto See+1
  }
}
actor Archvile native
{
  Health 700 Radius 20 Height 56 Mass 500 Speed 15 PainChance 10 Monster MaxTargetRange 896
  +QUICKTORETALIATE +FLOORCLIP +NOTARGET
  SeeSound ""vile/sight"" PainSound ""vile/pain"" DeathSound ""vile/death"" ActiveSound ""vile/active""
  States
  {
  Spawn:
    VILE AB 10 A_Look
    Loop
  See:
    VILE AABBCCDDEEFF 2 A_VileChase
    Loop
  Missile:
    VILE G 0 Bright A_VileStart
    VILE G 10 Bright A_FaceTarget
    VILE H 8 Bright A_VileTarget
    VILE IJKLMN 8 Bright A_FaceTarget
    VILE O 8 Bright A_VileAttack
    VILE P 20 Bright
    Goto See
  Heal:
    VILE ""[\]"" 10 Bright
    Goto See
  Pain:
    VILE Q 5
    VILE Q 5 A_Pain
    Goto See
  Death:
    VILE Q 7
    VILE R 7 A_Scream
    VILE S 7 A_NoBlocking
    VILE TUVWXY 7
    VILE Z -1
    Stop
  }
}
actor Cyberdemon native
{
  Health 4000 Radius 40 Height 110 Mass 1000 Speed 16 PainChance 20 Monster MinMissileChance 160
  +BOSS +MISSILEMORE +FLOORCLIP +NORADIUSDMG +DONTMORPH +BOSSDEATH
  SeeSound ""cyber/sight"" PainSound ""cyber/pain"" DeathSound ""cyber/death"" ActiveSound ""cyber/active""
  States
  {
  Spawn:
    CYBR AB 10 A_Look
    Loop
  See:
    CYBR A 3 A_Hoof
    CYBR ABBCC 3 A_Chase
    CYBR D 3 A_Metal
    CYBR D 3 A_Chase
    Loop
  Missile:
    CYBR E 6 A_FaceTarget
    CYBR F 12 A_CyberAttack
    CYBR E 12 A_FaceTarget
    CYBR F 12 A_CyberAttack
    CYBR E 12 A_FaceTarget
    CYBR F 12 A_CyberAttack
    Goto See
  Pain:
    CYBR G 10 A_Pain
    Goto See
  Death:
    CYBR H 10
    CYBR I 10 A_Scream
    CYBR JKL 10
    CYBR M 10 A_NoBlocking
    CYBR NO 10
    CYBR P 30
    CYBR P -1 A_BossDeath
    Stop
  }
}
actor SpiderMastermind native
{
  Health 3000 Radius 128 Height 100 Mass 1000 Speed 12 PainChance 40 Monster MinMissileChance 160
  +BOSS +MISSILEMORE +FLOORCLIP +NORADIUSDMG +DONTMORPH +BOSSDEATH
  SeeSound ""spider/sight"" AttackSound ""spider/attack"" PainSound ""spider/pain"" DeathSound ""spider/death"" ActiveSound ""spider/active""
  States
  {
  Spawn:
    SPID AB 10 A_Look
    Loop
  See:
    SPID A 3 A_Metal
    SPID ABB 3 A_Chase
    SPID C 3 A_Metal
    SPID CDD 3 A_Chase
    SPID E 3 A_Metal
    SPID EFF 3 A_Chase
    Loop
  Missile:
    SPID A 20 Bright A_FaceTarget
    SPID G 4 Bright A_SPosAttackUseAtkSound
    SPID H 4 Bright A_SPosAttackUseAtkSound
    SPID H 1 Bright A_SpidRefire
    Goto Missile+1
  Pain:
    SPID I 3
    SPID I 3 A_Pain
    Goto See
  Death:
    SPID J 20 A_Scream
    SPID K 10 A_NoBlocking
    SPID LMNOPQR 10
    SPID S 30
    SPID S -1 A_BossDeath
    Stop
  }
}
actor CommanderKeen native
{
  Health 100 Radius 16 Height 72 Mass 10000000 PainChance 256 Monster -COUNTKILL +SPAWNCEILING +NOGRAVITY +SHOOTABLE +SOLID
  PainSound ""keen/pain"" DeathSound ""keen/death""
  States
  {
  Spawn:
    KEEN A -1
    Loop
  Death:
    KEEN AB 6
    KEEN C 6 A_Scream
    KEEN DEFGH 6
    KEEN I 6
    KEEN J 6
    KEEN K 6 A_KeenDie
    KEEN L -1
    Stop
  Pain:
    KEEN M 4
    KEEN M 8 A_Pain
    Goto Spawn
  }
}
actor BossBrain native { Health 250 Mass 10000000 PainChance 255 +SOLID +SHOOTABLE +NOICEDEATH +OLDRADIUSDMG }
actor BossEye native { Height 32 +NOBLOCKMAP +NOSECTOR }
actor BossTarget : SpecialSpot native { Height 32 +NOBLOCKMAP +NOSECTOR }
actor MBFHelperDog native { Health 500 Speed 10 PainChance 180 Radius 12 Height 28 Mass 100 Monster }
actor Clip : Ammo native {}
actor ClipBox : Clip native {}
actor RocketAmmo : Ammo native {}
actor RocketBox : RocketAmmo native {}
actor Cell : Ammo native {}
actor CellPack : Cell native {}
actor Shell : Ammo native {}
actor ShellBox : Shell native {}
actor Shotgun : DoomWeapon native {}
actor Chaingun : DoomWeapon native {}
";
    }
}
