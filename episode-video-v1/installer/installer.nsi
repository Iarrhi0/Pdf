; Installeur Episode Search Video — By Iarrhi
; Compilation : makensis -DSRC=<dossier de l'appli> -DOUT=<setup.exe> installer.nsi
Unicode true
ManifestDPIAware true
SetCompressor /SOLID lzma

!include "MUI2.nsh"
!include "x64.nsh"
!include "FileFunc.nsh"

!define APPNAME "Episode Search Video"
!define APPVER "1.0"
!define EXE "EpisodeSearchVideo.exe"
!define UNKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\EpisodeSearchVideo"
!ifndef SRC
  !define SRC "..\dist\Episode-Search-Video-x64"
!endif
!ifndef OUT
  !define OUT "Episode-Search-Video-Setup.exe"
!endif

Name "${APPNAME}"
OutFile "${OUT}"
InstallDir "$LOCALAPPDATA\Programs\${APPNAME}"
InstallDirRegKey HKCU "${UNKEY}" "InstallLocation"
RequestExecutionLevel user
BrandingText "By Iarrhi"
VIProductVersion "1.0.0.0"
VIAddVersionKey /LANG=1036 "ProductName" "${APPNAME}"
VIAddVersionKey /LANG=1036 "CompanyName" "Iarrhi"
VIAddVersionKey /LANG=1036 "FileDescription" "Installeur ${APPNAME}"
VIAddVersionKey /LANG=1036 "FileVersion" "${APPVER}"
VIAddVersionKey /LANG=1036 "ProductVersion" "${APPVER}"
VIAddVersionKey /LANG=1036 "LegalCopyright" "By Iarrhi"

!define MUI_ICON "${SRC}\Assets\logo.ico"
!define MUI_UNICON "${SRC}\Assets\logo.ico"
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TITLE "Installation de ${APPNAME}"
!define MUI_WELCOMEPAGE_TEXT "Moteur de téléchargement multi-connexion, détection des vidéos et des séries, bloqueur de pubs.$\r$\n$\r$\nAucun droit administrateur n'est nécessaire.$\r$\n$\r$\nClique sur Suivant pour continuer."
!define MUI_FINISHPAGE_RUN "$INSTDIR\${EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "Lancer ${APPNAME}"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "French"

Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONSTOP "${APPNAME} nécessite Windows 64 bits."
    Abort
  ${EndIf}
FunctionEnd

Section "!${APPNAME} (obligatoire)" SecMain
  SectionIn RO
  ; ferme l'appli si elle tourne (mise à jour par-dessus l'ancienne version)
  nsExec::Exec 'taskkill /IM ${EXE} /F'
  Sleep 800
  SetOutPath "$INSTDIR"
  File /r "${SRC}\*.*"
  WriteUninstaller "$INSTDIR\Desinstaller.exe"

  CreateDirectory "$SMPROGRAMS\${APPNAME}"
  CreateShortCut "$SMPROGRAMS\${APPNAME}\${APPNAME}.lnk" "$INSTDIR\${EXE}" "" "$INSTDIR\${EXE}" 0
  CreateShortCut "$SMPROGRAMS\${APPNAME}\Désinstaller ${APPNAME}.lnk" "$INSTDIR\Desinstaller.exe"

  WriteRegStr HKCU "${UNKEY}" "DisplayName" "${APPNAME}"
  WriteRegStr HKCU "${UNKEY}" "DisplayVersion" "${APPVER}"
  WriteRegStr HKCU "${UNKEY}" "Publisher" "Iarrhi"
  WriteRegStr HKCU "${UNKEY}" "DisplayIcon" "$INSTDIR\${EXE},0"
  WriteRegStr HKCU "${UNKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNKEY}" "UninstallString" '"$INSTDIR\Desinstaller.exe"'
  WriteRegStr HKCU "${UNKEY}" "QuietUninstallString" '"$INSTDIR\Desinstaller.exe" /S'
  WriteRegDWORD HKCU "${UNKEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNKEY}" "NoRepair" 1
  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  IntFmt $0 "0x%08X" $0
  WriteRegDWORD HKCU "${UNKEY}" "EstimatedSize" "$0"

  Call CheckPrerequisites
SectionEnd

!ifdef TOOLS
Section "Moteur complet : ffmpeg + yt-dlp + aria2 (multi-connexions)" SecTools
  SectionIn RO
  SetOutPath "$LOCALAPPDATA\EpisodeSearchVideo\Tools"
  File "${TOOLS}\ffmpeg.exe"
  File "${TOOLS}\yt-dlp.exe"
  File "${TOOLS}\aria2c.exe"
  SetOutPath "$INSTDIR"
SectionEnd

!endif
Section "Raccourci sur le Bureau" SecDesktop
  CreateShortCut "$DESKTOP\${APPNAME}.lnk" "$INSTDIR\${EXE}" "" "$INSTDIR\${EXE}" 0
SectionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SecMain} "Le programme et ses fichiers."
  !insertmacro MUI_DESCRIPTION_TEXT ${SecDesktop} "Ajoute une icône sur le Bureau."
!insertmacro MUI_FUNCTION_DESCRIPTION_END

; Vérifie .NET Desktop Runtime 8 (x64) et WebView2, propose le téléchargement si absent
Function CheckPrerequisites
  StrCpy $0 "0"
  ${If} ${FileExists} "$PROGRAMFILES64\dotnet\shared\Microsoft.WindowsDesktop.App\8.*"
    StrCpy $0 "1"
  ${EndIf}
  ${If} $0 == "0"
    MessageBox MB_YESNO|MB_ICONEXCLAMATION "Le composant Microsoft « .NET Desktop Runtime 8 (x64) » est nécessaire et n'a pas été trouvé.$\r$\n$\r$\nOuvrir le téléchargement officiel Microsoft maintenant ?$\r$\n(installe-le puis lance ${APPNAME})" IDNO +2
      ExecShell "open" "https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe"
  ${EndIf}

  ReadRegStr $1 HKLM "SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}" "pv"
  ${If} $1 == ""
    ReadRegStr $1 HKCU "SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}" "pv"
  ${EndIf}
  ${If} $1 == ""
  ${OrIf} $1 == "0.0.0.0"
    MessageBox MB_YESNO|MB_ICONEXCLAMATION "Le composant « Microsoft Edge WebView2 Runtime » (navigateur intégré) n'a pas été trouvé.$\r$\n$\r$\nOuvrir le téléchargement officiel Microsoft maintenant ?" IDNO +2
      ExecShell "open" "https://go.microsoft.com/fwlink/p/?LinkId=2124703"
  ${EndIf}
FunctionEnd

Section "Uninstall"
  nsExec::Exec 'taskkill /IM ${EXE} /F'
  Sleep 800
  Delete "$DESKTOP\${APPNAME}.lnk"
  RMDir /r "$SMPROGRAMS\${APPNAME}"
  RMDir /r "$INSTDIR"
  DeleteRegKey HKCU "${UNKEY}"
  IfSilent done
  MessageBox MB_YESNO|MB_ICONQUESTION|MB_DEFBUTTON2 "Supprimer aussi tes réglages et ta file ?$\r$\n(tes vidéos téléchargées ne sont jamais supprimées)" IDNO done
    RMDir /r "$LOCALAPPDATA\EpisodeSearchVideo"
  done:
SectionEnd
