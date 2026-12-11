@echo off
setlocal EnableExtensions DisableDelayedExpansion
pushd "%~dp0" || exit /b 1
set "FRAMEWORK=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
set "CSC=%FRAMEWORK%\csc.exe"
if not exist "%CSC%" (
    >&2 echo Framework64 csc.exe was not found: "%CSC%"
    popd
    exit /b 2
)
if not exist "dist" mkdir "dist"
if errorlevel 1 (
    popd
    exit /b 1
)
echo Building with "%CSC%" ^(C# 5^)
"%CSC%" /nologo /noconfig /nostdlib+ /langversion:5 /target:winexe /platform:anycpu /optimize+ /warn:4 /warnaserror+ ^
  /out:"dist\GoldIsComing.exe" /win32icon:"assets\app.ico" ^
  /reference:"%FRAMEWORK%\mscorlib.dll" ^
  /reference:"%FRAMEWORK%\System.dll" ^
  /reference:"%FRAMEWORK%\System.Drawing.dll" ^
  /reference:"%FRAMEWORK%\System.Windows.Forms.dll" ^
  /resource:"assets\sprites\ingot_01.png",GoldIsComing.sprites.ingot_01.png ^
  /resource:"assets\sprites\ingot_02.png",GoldIsComing.sprites.ingot_02.png ^
  /resource:"assets\sprites\ingot_03.png",GoldIsComing.sprites.ingot_03.png ^
  /resource:"assets\sprites\ingot_04.png",GoldIsComing.sprites.ingot_04.png ^
  /resource:"assets\sprites\coin_01.png",GoldIsComing.sprites.coin_01.png ^
  /resource:"assets\sprites\coin_02.png",GoldIsComing.sprites.coin_02.png ^
  /resource:"assets\sprites\coin_03.png",GoldIsComing.sprites.coin_03.png ^
  /resource:"assets\sprites\coin_04.png",GoldIsComing.sprites.coin_04.png ^
  /resource:"assets\sprites\cat_idle.png",GoldIsComing.sprites.cat_idle.png ^
  /resource:"assets\sprites\cat_wave.png",GoldIsComing.sprites.cat_wave.png ^
  /resource:"assets\sprites\cat_panic.png",GoldIsComing.sprites.cat_panic.png ^
  /resource:"assets\sprites\god_idle.png",GoldIsComing.sprites.god_idle.png ^
  /resource:"assets\sprites\god_wave.png",GoldIsComing.sprites.god_wave.png ^
  /resource:"assets\sprites\god_panic.png",GoldIsComing.sprites.god_panic.png ^
  /resource:"assets\sprites\lantern.png",GoldIsComing.sprites.lantern.png ^
  /resource:"assets\audio\coin_clink_1.wav",GoldIsComing.audio.coin_clink_1.wav ^
  /resource:"assets\audio\coin_clink_2.wav",GoldIsComing.audio.coin_clink_2.wav ^
  /resource:"assets\audio\coin_clink_3.wav",GoldIsComing.audio.coin_clink_3.wav ^
  /resource:"assets\audio\cascade.wav",GoldIsComing.audio.cascade.wav ^
  /resource:"assets\audio\summon.wav",GoldIsComing.audio.summon.wav ^
  /resource:"assets\audio\burst.wav",GoldIsComing.audio.burst.wav ^
  /resource:"assets\app.ico",GoldIsComing.app.ico ^
  "src\NativeWin32.cs" "src\AssetStore.cs" "src\AudioEngine.cs" "src\PhysicsWorld.cs" ^
  "src\Renderer.cs" "src\TrayAndApp.cs" "src\Program.cs"
set "RESULT=%ERRORLEVEL%"
if "%RESULT%"=="0" echo Build succeeded: 0 errors, 0 warnings. dist\GoldIsComing.exe
popd
exit /b %RESULT%

