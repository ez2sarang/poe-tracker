; coding: UTF-8
Unicode true
RequestExecutionLevel user
SetCompressor /SOLID lzma
SetCompressorDictSize 32

!include "MUI2.nsh"
!include "x64.nsh"
!include "FileFunc.nsh"

!define APP "PoE 커서·물약 도우미"
!define EXE "PoEPlasmaTrail.exe"
!define UNINSTALL "Software\Microsoft\Windows\CurrentVersion\Uninstall\PoETrayHelper"
!define STARTUP "Software\Microsoft\Windows\CurrentVersion\Run"
!ifndef VERSION
    !error "Build using build-installer.ps1 so installer metadata matches the application."
!endif

Name "${APP}"
OutFile "..\out\PoE-Cursor-Flask-Setup.exe"
InstallDir "$LOCALAPPDATA\PoEPlasmaTrail"
InstallDirRegKey HKCU "${UNINSTALL}" "InstallLocation"
VIProductVersion "${VERSION}.0"
VIAddVersionKey /LANG=1042 "ProductName" "${APP}"
VIAddVersionKey /LANG=1042 "FileDescription" "${APP} 설치"
VIAddVersionKey /LANG=1042 "ProductVersion" "${VERSION}"
VIAddVersionKey /LANG=1042 "FileVersion" "${VERSION}"
VIAddVersionKey /LANG=1042 "LegalCopyright" "YoloMouse 및 각 구성 요소의 라이선스 참조"

!define MUI_ABORTWARNING
!define MUI_ICON "..\branding\poe-helper.ico"
!define MUI_UNICON "..\branding\poe-helper.ico"
!define MUI_FINISHPAGE_RUN "$INSTDIR\${EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "PoE 커서·물약 도우미 실행"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "Korean"

Function .onInit
    SetShellVarContext current
    ${IfNot} ${RunningX64}
        MessageBox MB_OK|MB_ICONSTOP "Windows 64비트가 필요합니다." /SD IDOK
        SetErrorLevel 1
        Quit
    ${EndIf}
FunctionEnd

Section "설치"
    InitPluginsDir
    File "/oname=$PLUGINSDIR\${EXE}" "..\out\${EXE}"
    ClearErrors
    ExecWait '"$PLUGINSDIR\${EXE}" --prepare-install "$INSTDIR\${EXE}"' $0
    IfErrors unavailable
    StrCmp $0 0 ready
unavailable:
    MessageBox MB_OK|MB_ICONSTOP "실행 중인 PoE 커서 도우미를 종료한 뒤 설치 프로그램을 다시 실행해 주세요." /SD IDOK
    SetErrorLevel 1
    Abort
ready:
    SetOutPath "$INSTDIR"
    File "..\out\${EXE}"
    File "/oname=PoEFlaskElevator.exe" "..\out\${EXE}"
    File "/oname=LICENSE-YoloMouse.txt" "..\..\..\LICENSE.md"
    SetOutPath "$INSTDIR\worker"
    File /r "..\out\payload\worker\*"
    SetOutPath "$INSTDIR"
    WriteUninstaller "$INSTDIR\Uninstall.exe"
    CreateShortCut "$SMPROGRAMS\${APP}.lnk" "$INSTDIR\${EXE}" "" "$INSTDIR\${EXE}" 0
    Delete "$SMPROGRAMS\PoE Plasma Trail.lnk"
    WriteRegStr HKCU "${UNINSTALL}" "DisplayName" "${APP}"
    WriteRegStr HKCU "${UNINSTALL}" "DisplayVersion" "${VERSION}"
    WriteRegStr HKCU "${UNINSTALL}" "DisplayIcon" "$INSTDIR\${EXE}"
    WriteRegStr HKCU "${UNINSTALL}" "InstallLocation" "$INSTDIR"
    WriteRegStr HKCU "${UNINSTALL}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
    WriteRegDWORD HKCU "${UNINSTALL}" "NoModify" 1
    WriteRegDWORD HKCU "${UNINSTALL}" "NoRepair" 1
SectionEnd

Function .onInstSuccess
    IfSilent 0 finished
    ${GetParameters} $1
    ClearErrors
    ${GetOptions} $1 "/POEUPDATE" $2
    ${IfNot} ${Errors}
        ClearErrors
        ${GetOptions} $1 "/RESUMEFLASKS" $2
        StrCpy $3 ""
        ${IfNot} ${Errors}
            StrCpy $3 " --resume-flasks"
        ${EndIf}
        ClearErrors
        Exec '"$INSTDIR\${EXE}"$3'
        IfErrors launchError finished
    ${EndIf}
    Goto finished
launchError:
    SetErrorLevel 1
finished:
    ClearErrors
FunctionEnd

Section "Uninstall"
    SetShellVarContext current
    IfFileExists "$INSTDIR\${EXE}" 0 ready
    ClearErrors
    ExecWait '"$INSTDIR\${EXE}" --prepare-install "$INSTDIR\${EXE}"' $0
    IfErrors unavailable
    StrCmp $0 0 ready
unavailable:
    MessageBox MB_OK|MB_ICONSTOP "실행 중인 PoE 커서 도우미를 종료한 뒤 다시 제거해 주세요." /SD IDOK
    SetErrorLevel 1
    Abort
ready:
    !include "..\out\delete-worker.nsh"
    SetRegView 64
    ReadRegStr $1 HKCU "${STARTUP}" "PoEPlasmaTrail"
    ${If} $1 == '"$INSTDIR\${EXE}"'
        DeleteRegValue HKCU "${STARTUP}" "PoEPlasmaTrail"
    ${EndIf}
    SetRegView default
    Delete "$SMPROGRAMS\${APP}.lnk"
    Delete "$INSTDIR\${EXE}"
    Delete "$INSTDIR\PoEFlaskElevator.exe"
    Delete "$INSTDIR\LICENSE-YoloMouse.txt"
    Delete "$INSTDIR\Uninstall.exe"
    DeleteRegKey HKCU "${UNINSTALL}"
    RMDir "$INSTDIR"
SectionEnd
