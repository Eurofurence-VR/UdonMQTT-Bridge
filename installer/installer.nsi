; UdonMQTT-Bridge installer (NSIS 3, built by build-publish.ps1).
;
; Installs for the current user, without administrator rights. Settings and logs live in
; %LOCALAPPDATA%\UdonMQTT and are kept on update and uninstall.
;
; Command line:  /S  silent      /D=<dir>  install folder (last argument, no quotes)
; Exit codes:    0 done          1 cancelled          2 bridge running or files not writable
;
; Defines from the build script:
;   VERSION      e.g. 1.8.0
;   PAYLOAD_DIR  folder with the published files
;   FILE_LIST    generated include with the macro RemovePayload (one Delete per file)
;   OUT_FILE     installer to write

Unicode true
SetCompressor /SOLID lzma

!include LogicLib.nsh
!include nsDialogs.nsh
!include WinMessages.nsh
!include FileFunc.nsh
!include "${FILE_LIST}"

!define APP        "UdonMQTT-Bridge"
!define EXE        "UdonMQTT-Bridge.exe"
!define DATA_DIR   "$LOCALAPPDATA\UdonMQTT"
!define ARP        "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP}"
!define URL        "https://github.com/Eurofurence-VR/UdonMQTT-Bridge"
!define DOTNET_URL "https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe"

; Client area in pixels, with the proportions of a Windows 95 wizard: picture on the left,
; page to the right of it, line, buttons.
!define CLIENT_W 434
!define CLIENT_H 299
!define PANEL_W  122
!define PANEL_H  227
!define PAGE_X   148
!define PAGE_W   276
!define PHONE1   "i 82, i 56"
!define PHONE2   "i 12, i 160"

Name "${APP}"
Caption "${APP} ${VERSION} Setup"
UninstallCaption "${APP} Uninstall"
BrandingText " "
OutFile "${OUT_FILE}"
InstallDir "$LOCALAPPDATA\Programs\${APP}"
InstallDirRegKey HKCU "${ARP}" "InstallLocation"
RequestExecutionLevel user
Icon "..\UdonMQTT-Bridge\Assets\mqtt_icon.ico"
UninstallIcon "..\UdonMQTT-Bridge\Assets\mqtt_icon.ico"

; Unthemed controls in the dialog font of Windows 95.
XPStyle off
SetFont "MS Sans Serif" 8
InstallColors /windows
InstProgressFlags
ShowInstDetails show
ShowUninstDetails show

VIProductVersion "${VERSION}.0"
VIAddVersionKey ProductName "${APP}"
VIAddVersionKey ProductVersion "${VERSION}"
VIAddVersionKey FileVersion "${VERSION}"
VIAddVersionKey FileDescription "${APP} Setup"
VIAddVersionKey LegalCopyright "Copyright (c) 2026 Cyrus Otter, MIT License"

Var Panel
Var Font
Var StepIcon
Var HasDotNet
Var RunBox
Var DirBox
Var MenuLink
Var MenuLinkBox
Var DeskLink
Var DeskLinkBox

; ---------------------------------------------------------------------------- icons

; Pushes the 32x32 icon with group ID <id> of a Windows DLL. The icons are read from the
; running system and are not part of the installer; phone.ico stands in for a missing one.
!macro GetIcon un
Function ${un}GetIcon
  Exch $0
  Exch
  Exch $1
  Push $2
  Push $3
  StrCpy $3 0
  System::Call 'kernel32::LoadLibraryExW(w "$SYSDIR\$1", p 0, i 0x22) p .r2'
  ${If} $2 P<> 0
    System::Call 'user32::LoadImageW(p r2, p r0, i 1, i 32, i 32, i 0) p .r3'
    System::Call 'kernel32::FreeLibrary(p r2)'
  ${EndIf}
  ${If} $3 P= 0
    System::Call 'user32::LoadImageW(p 0, w "$PLUGINSDIR\phone.ico", i 1, i 32, i 32, i 0x10) p .r3'
  ${EndIf}
  StrCpy $0 $3
  Pop $3
  Pop $2
  Pop $1
  Exch $0
FunctionEnd
!macroend
!insertmacro GetIcon ""
!insertmacro GetIcon "un."

!macro LoadSysIcon dll id
  Push "${dll}"
  Push ${id}
  !ifdef __UNINSTALL__
    Call un.GetIcon
  !else
    Call GetIcon
  !endif
!macroend

; Paints an icon into the panel bitmap. $R1 = DC with the bitmap.
!macro PanelIcon dll id pos
  !insertmacro LoadSysIcon "${dll}" ${id}
  Pop $R4
  System::Call 'user32::DrawIconEx(p R1, ${pos}, p R4, i 32, i 32, i 0, p 0, i 3)'
  System::Call 'user32::DestroyIcon(p R4)'
!macroend

; Shows an icon in the icon control $StepIcon.
!macro SetStepIcon dll id
  ${If} $StepIcon P<> 0
    !insertmacro LoadSysIcon "${dll}" ${id}
    Pop $R4
    SendMessage $StepIcon ${STM_SETICON} $R4 0
  ${EndIf}
!macroend

; An icon control in an nsDialogs page.
!macro PageIcon dll id x y
  nsDialogs::CreateControl STATIC ${WS_VISIBLE}|${WS_CHILD}|${SS_ICON} 0 ${x} ${y} 32 32 ""
  Pop $StepIcon
  !insertmacro SetStepIcon "${dll}" ${id}
!macroend

; ---------------------------------------------------------------------------- window

!macro Place parent id x y w h
  GetDlgItem $R4 ${parent} ${id}
  System::Call 'user32::MoveWindow(p R4, i ${x}, i ${y}, i ${w}, i ${h}, i 1)'
!macroend

; Classic window frame, the window layout and the picture.
!macro WindowInit un
Function ${un}WindowInit
  System::Call 'uxtheme::SetWindowTheme(p $HWNDPARENT, w " ", w " ")'
  System::Call 'dwmapi::DwmSetWindowAttribute(p $HWNDPARENT, i 2, *i 1, i 4)'

  ; window size for the wanted client size, centred on the primary screen
  System::Call '*(i 0, i 0, i ${CLIENT_W}, i ${CLIENT_H}) p .R7'
  System::Call 'user32::GetWindowLongW(p $HWNDPARENT, i -16) i .R5'
  System::Call 'user32::GetWindowLongW(p $HWNDPARENT, i -20) i .R6'
  System::Call 'user32::AdjustWindowRectEx(p R7, i R5, i 0, i R6)'
  System::Call '*$R7(i .R0, i .R1, i .R2, i .R3)'
  System::Free $R7
  IntOp $R2 $R2 - $R0
  IntOp $R3 $R3 - $R1
  System::Call 'user32::GetSystemMetrics(i 0) i .R0'
  System::Call 'user32::GetSystemMetrics(i 1) i .R1'
  IntOp $R0 $R0 - $R2
  IntOp $R0 $R0 / 2
  IntOp $R1 $R1 - $R3
  IntOp $R1 $R1 / 2
  System::Call 'user32::SetWindowPos(p $HWNDPARENT, p 0, i R0, i R1, i R2, i R3, i 0x34)'

  !insertmacro Place $HWNDPARENT 1018 ${PAGE_X} 11 ${PAGE_W} 230
  ; the line above the buttons is the only static control without an ID
  FindWindow $R4 "Static" "" $HWNDPARENT
  System::Call 'user32::MoveWindow(p R4, i 11, i 250, i 413, i 2, i 1)'
  !insertmacro Place $HWNDPARENT 3 190 264 75 23
  !insertmacro Place $HWNDPARENT 1 265 264 75 23
  !insertmacro Place $HWNDPARENT 2 349 264 75 23
  GetDlgItem $R4 $HWNDPARENT 1028
  ShowWindow $R4 ${SW_HIDE}

  InitPluginsDir
  File "/oname=$PLUGINSDIR\panel.bmp" "panel.bmp"
  File "/oname=$PLUGINSDIR\phone.ico" "phone.ico"
  System::Call 'user32::LoadImageW(p 0, w "$PLUGINSDIR\panel.bmp", i 0, i 0, i 0, i 0x2010) p .R0'
  System::Call 'gdi32::CreateCompatibleDC(p 0) p .R1'
  System::Call 'gdi32::SelectObject(p R1, p R0) p .R2'
  !insertmacro PanelIcon "rasdlg.dll" 52 "${PHONE1}"
  !insertmacro PanelIcon "rasdlg.dll" 52 "${PHONE2}"
  System::Call 'gdi32::SelectObject(p R1, p R2)'
  System::Call 'gdi32::DeleteDC(p R1)'

  System::Call 'user32::CreateWindowExW(i 0, w "STATIC", w "", i 0x5000000E, i 11, i 11, i ${PANEL_W}, i ${PANEL_H}, p $HWNDPARENT, p 0, p 0, p 0) p .s'
  Pop $Panel
  SendMessage $Panel ${STM_SETIMAGE} 0 $R0
FunctionEnd
!macroend
!insertmacro WindowInit ""
!insertmacro WindowInit "un."

; The progress page: icon, status line, bar and log, resized to the page area.
!macro InstFilesInit un
Function ${un}InstFilesInit
  FindWindow $R3 "#32770" "" $HWNDPARENT
  System::Call 'user32::SetWindowPos(p R3, p 0, i 0, i 0, i ${PAGE_W}, i 230, i 0x16)'
  ; the icon is the static control that is not the status line
  GetDlgItem $R5 $R3 1006
  FindWindow $StepIcon "Static" "" $R3
  ${If} $StepIcon P= $R5
    FindWindow $StepIcon "Static" "" $R3 $R5
  ${EndIf}
  System::Call 'user32::MoveWindow(p $StepIcon, i 0, i 0, i 32, i 32, i 1)'
  !insertmacro Place $R3 1006 42 2 234 13
  !insertmacro Place $R3 1004 42 18 234 14
  !insertmacro Place $R3 1016 0 44 ${PAGE_W} 184
  GetDlgItem $R4 $R3 1027
  ShowWindow $R4 ${SW_HIDE}
  !insertmacro SetStepIcon "netshell.dll" 194
FunctionEnd
!macroend
!insertmacro InstFilesInit ""
!insertmacro InstFilesInit "un."

; ---------------------------------------------------------------------------- pages

Page custom WelcomePage
Page custom FolderPage FolderLeave
Page instfiles "" InstFilesInit
Page custom FinishPage FinishLeave

UninstPage custom un.ConfirmPage un.ConfirmLeave
UninstPage instfiles "" un.InstFilesInit

SubCaption 3 " "
SubCaption 4 " "
UninstallSubCaption 1 " "
UninstallSubCaption 2 " "
MiscButtonText "< &Back" "&Next >" "Cancel" "Finish"
InstallButtonText "&Install"
UninstallButtonText "&Uninstall"

Function .onInit
  Call FindDotNet
  StrCpy $MenuLink ${BST_CHECKED}
  StrCpy $DeskLink ${BST_UNCHECKED}
  ${If} ${FileExists} "$DESKTOP\${APP}.lnk"
    StrCpy $DeskLink ${BST_CHECKED}
  ${EndIf}
FunctionEnd

Function .onGUIInit
  Call WindowInit
  CreateFont $Font "MS Sans Serif" 8 700
FunctionEnd

Function un.onGUIInit
  Call un.WindowInit
FunctionEnd

; $HasDotNet = 1 when a .NET 8 Desktop Runtime (x64) is installed.
Function FindDotNet
  StrCpy $HasDotNet 0
  FindFirst $0 $1 "$PROGRAMFILES64\dotnet\shared\Microsoft.WindowsDesktop.App\8.*"
  ${If} $1 != ""
    StrCpy $HasDotNet 1
  ${EndIf}
  FindClose $0
FunctionEnd

Function WelcomePage
  nsDialogs::Create 1018
  Pop $0
  ${NSD_CreateLabel} 0 0 276 14 "Welcome to the ${APP} Setup"
  Pop $1
  SendMessage $1 ${WM_SETFONT} $Font 1
  ${NSD_CreateLabel} 0 22 276 42 "This will install ${APP} ${VERSION} on your computer."
  Pop $1
  ${NSD_CreateLabel} 0 68 276 42 "If the bridge is running, close it before you continue. Existing settings and logs are kept."
  Pop $1
  ${If} $HasDotNet == 0
    ${NSD_CreateLabel} 0 114 276 56 "The .NET 8 Desktop Runtime was not found on this computer. The bridge needs it to run."
    Pop $1
  ${EndIf}
  ${NSD_CreateLabel} 0 212 276 14 "To continue, click Next."
  Pop $1
  nsDialogs::Show
FunctionEnd

Function FolderPage
  nsDialogs::Create 1018
  Pop $0
  ${NSD_CreateLabel} 0 0 276 14 "&Install ${APP} ${VERSION} in this folder:"
  Pop $1
  ${NSD_CreateDirRequest} 0 18 276 22 "$INSTDIR"
  Pop $DirBox
  ${NSD_CreateBrowseButton} 201 46 75 23 "B&rowse..."
  Pop $1
  ${NSD_OnClick} $1 BrowseFolder
  ${NSD_CreateLabel} 0 88 276 14 "Create shortcuts:"
  Pop $1
  !insertmacro PageIcon "netshell.dll" 194 0 108
  ${NSD_CreateCheckbox} 44 106 232 16 "In the &Start menu"
  Pop $MenuLinkBox
  ${NSD_SetState} $MenuLinkBox $MenuLink
  ${NSD_CreateCheckbox} 44 126 232 16 "On the &desktop"
  Pop $DeskLinkBox
  ${NSD_SetState} $DeskLinkBox $DeskLink
  ${NSD_CreateLabel} 0 212 276 14 "Click Install to start the installation."
  Pop $1
  GetDlgItem $1 $HWNDPARENT 1
  SendMessage $1 ${WM_SETTEXT} 0 "STR:&Install"
  nsDialogs::Show
FunctionEnd

Function BrowseFolder
  Pop $0
  ${NSD_GetText} $DirBox $1
  nsDialogs::SelectFolderDialog "Select the folder for ${APP}:" "$1"
  Pop $1
  ${If} $1 != error
    ${GetFileName} "$1" $2
    ${If} $2 != "${APP}"
      StrCpy $2 $1 1 -1
      ${If} $2 != "\"
        StrCpy $1 "$1\"
      ${EndIf}
      StrCpy $1 "$1${APP}"
    ${EndIf}
    ${NSD_SetText} $DirBox $1
  ${EndIf}
FunctionEnd

Function FolderLeave
  ${NSD_GetText} $DirBox $0
  StrCpy $1 $0 1 1
  StrCpy $2 $0 2
  ${If} $1 != ":"
  ${AndIf} $2 != "\\"
    MessageBox MB_OK|MB_ICONEXCLAMATION "Type a full path with a drive letter, for example C:\Tools\${APP}."
    Abort
  ${EndIf}
  StrCpy $INSTDIR $0
  ${NSD_GetState} $MenuLinkBox $MenuLink
  ${NSD_GetState} $DeskLinkBox $DeskLink
FunctionEnd

Function FinishPage
  nsDialogs::Create 1018
  Pop $0
  ${NSD_CreateLabel} 0 0 276 28 "Setup has finished installing:"
  Pop $1
  ${NSD_CreateText} 0 34 276 22 "${APP} ${VERSION}"
  Pop $1
  SendMessage $1 ${EM_SETREADONLY} 1 0
  ${If} $HasDotNet == 1
    ${NSD_CreateCheckbox} 0 72 276 16 "&Start ${APP} now"
    Pop $RunBox
    ${NSD_Check} $RunBox
  ${Else}
    StrCpy $RunBox 0
    ${NSD_CreateLabel} 0 72 276 42 "The bridge needs the .NET 8 Desktop Runtime (x64), which was not found on this computer. Install it before you start the bridge."
    Pop $1
    ${NSD_CreateButton} 0 124 150 23 "&Download .NET 8..."
    Pop $1
    ${NSD_OnClick} $1 GetDotNet
  ${EndIf}
  GetDlgItem $1 $HWNDPARENT 3
  EnableWindow $1 0
  nsDialogs::Show
FunctionEnd

Function GetDotNet
  Pop $0
  ExecShell "open" "${DOTNET_URL}"
FunctionEnd

Function FinishLeave
  ${If} $RunBox P<> 0
    ${NSD_GetState} $RunBox $0
    ${If} $0 == ${BST_CHECKED}
      SetOutPath "$INSTDIR"
      Exec '"$INSTDIR\${EXE}"'
    ${EndIf}
  ${EndIf}
FunctionEnd

Var DeleteData
Var DeleteDataBox

Function un.ConfirmPage
  nsDialogs::Create 1018
  Pop $0
  !insertmacro PageIcon "netshell.dll" 194 0 0
  ${NSD_CreateLabel} 44 2 232 28 "${APP} will be removed from this computer."
  Pop $1
  ${NSD_CreateLabel} 0 50 276 14 "Folder:"
  Pop $1
  ${NSD_CreateText} 0 68 276 22 "$INSTDIR"
  Pop $1
  SendMessage $1 ${EM_SETREADONLY} 1 0
  ${NSD_CreateCheckbox} 0 108 276 16 "Also delete my &settings and logs"
  Pop $DeleteDataBox
  ${NSD_CreateLabel} 16 128 260 28 "Broker address, password and topics in $\r$\n${DATA_DIR}"
  Pop $1
  nsDialogs::Show
FunctionEnd

Function un.ConfirmLeave
  ${NSD_GetState} $DeleteDataBox $DeleteData
FunctionEnd

; ---------------------------------------------------------------------------- install

; Waits until the installed exe can be written, which it cannot while the bridge runs.
; The bridge is never closed from here: it may be serving a live world.
!macro WaitForExe un
Function ${un}WaitForExe
  ${Do}
    ${IfNot} ${FileExists} "$INSTDIR\${EXE}"
      ${Break}
    ${EndIf}
    ClearErrors
    FileOpen $0 "$INSTDIR\${EXE}" a
    ${IfNot} ${Errors}
      FileClose $0
      ${Break}
    ${EndIf}
    MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "${APP} is running.$\r$\n$\r$\nStop the bridge, close its window and click Retry." /SD IDCANCEL IDRETRY retry
    SetErrorLevel 2
    Abort "${APP} is still running."
    retry:
  ${Loop}
FunctionEnd
!macroend
!insertmacro WaitForExe ""
!insertmacro WaitForExe "un."

Section "-Program files" SEC_FILES
  Call WaitForExe

  ; The uninstaller of the installed version knows its files, so none of them stay behind.
  ${If} ${FileExists} "$INSTDIR\Uninstall.exe"
    ExecWait '"$INSTDIR\Uninstall.exe" /S /UPDATE _?=$INSTDIR'
  ${EndIf}

  SetOutPath "$INSTDIR"
  SetOverwrite try
  ClearErrors
  File /r "${PAYLOAD_DIR}\*.*"
  ${If} ${Errors}
    SetErrorLevel 2
    Abort "The files could not be written to $INSTDIR."
  ${EndIf}

  WriteUninstaller "$INSTDIR\Uninstall.exe"
  WriteRegStr HKCU "${ARP}" "DisplayName" "${APP}"
  WriteRegStr HKCU "${ARP}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${ARP}" "DisplayIcon" "$INSTDIR\${EXE}"
  WriteRegStr HKCU "${ARP}" "Publisher" "Cyrus Otter"
  WriteRegStr HKCU "${ARP}" "URLInfoAbout" "${URL}"
  WriteRegStr HKCU "${ARP}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${ARP}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${ARP}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${ARP}" "NoModify" 1
  WriteRegDWORD HKCU "${ARP}" "NoRepair" 1
  SectionGetSize ${SEC_FILES} $0
  WriteRegDWORD HKCU "${ARP}" "EstimatedSize" $0
SectionEnd

Section "-Shortcuts"
  SetOutPath "$INSTDIR"
  ${If} $MenuLink == ${BST_CHECKED}
    CreateShortcut "$SMPROGRAMS\${APP}.lnk" "$INSTDIR\${EXE}"
  ${Else}
    Delete "$SMPROGRAMS\${APP}.lnk"
  ${EndIf}
  ${If} $DeskLink == ${BST_CHECKED}
    CreateShortcut "$DESKTOP\${APP}.lnk" "$INSTDIR\${EXE}"
  ${Else}
    Delete "$DESKTOP\${APP}.lnk"
  ${EndIf}
SectionEnd

; ---------------------------------------------------------------------------- uninstall

Var Update

Section "-un.Program files"
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/UPDATE" $1
  StrCpy $Update 1
  ${If} ${Errors}
    StrCpy $Update 0
  ${EndIf}

  Call un.WaitForExe
  !insertmacro RemovePayload
  Delete "$INSTDIR\Uninstall.exe"
  SetOutPath "$TEMP"
  RMDir "$INSTDIR"

  ${If} $Update == 0
    Delete "$SMPROGRAMS\${APP}.lnk"
    Delete "$DESKTOP\${APP}.lnk"
    DeleteRegKey HKCU "${ARP}"
  ${EndIf}
SectionEnd

Section "-un.Settings and logs"
  ${If} $DeleteData == ${BST_CHECKED}
    Delete "${DATA_DIR}\mqtt_config.json"
    Delete "${DATA_DIR}\UdonMQTT_*.log"
    RMDir "${DATA_DIR}"
  ${EndIf}
SectionEnd
