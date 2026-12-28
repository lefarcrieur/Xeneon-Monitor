' ===================================================================
'  launch.vbs — Xeneon Monitor : demarre tout sans aucune fenetre.
'
'  Detection automatique de Python : aucune version ni chemin en dur.
'  LibreHardwareMonitor est cherche dans le dossier, puis aux
'  emplacements d'installation habituels.
'
'  Double-clic sur ce fichier, ou sur un raccourci qui pointe vers lui.
' ===================================================================
Option Explicit

Dim fso, sh, dossier, pythonw

Set fso = CreateObject("Scripting.FileSystemObject")
Set sh = CreateObject("WScript.Shell")

dossier = fso.GetParentFolderName(WScript.ScriptFullName)
sh.CurrentDirectory = dossier

' ------------------------------------------------------------------ '
'  Trouver pythonw.exe, quelle que soit l'installation
' ------------------------------------------------------------------ '
pythonw = ""

' 1. dans le dossier du projet (installation portable, venv)
If pythonw = "" Then
  If fso.FileExists(dossier & "\.venv\Scripts\pythonw.exe") Then
    pythonw = dossier & "\.venv\Scripts\pythonw.exe"
  End If
End If

' 2. la ou Windows l'annonce (le PATH)
If pythonw = "" Then
  pythonw = trouverDansPath("pythonw.exe")
End If
If pythonw = "" Then
  pythonw = trouverDansPath("python.exe")
End If

' 3. sous-dossiers de %LOCALAPPDATA%\Python (installation utilisateur)
If pythonw = "" Then
  Dim base, doss
  base = sh.ExpandEnvironmentStrings("%LOCALAPPDATA%") & "\Python"
  If fso.FolderExists(base) Then
    For Each doss In fso.GetFolder(base).SubFolders
      If fso.FileExists(doss.Path & "\pythonw.exe") Then
        pythonw = doss.Path & "\pythonw.exe"
        Exit For
      End If
    Next
  End If
End If

' 4. emplacements classiques d'une installation systeme
If pythonw = "" Then
  Dim racines, rac
  racines = Array(sh.ExpandEnvironmentStrings("%PROGRAMFILES%") & "\Python", _
                  sh.ExpandEnvironmentStrings("%LOCALAPPDATA%") & "\Programs\Python")
  For Each rac In racines
    If fso.FolderExists(rac) Then
      For Each doss In fso.GetFolder(rac).SubFolders
        If fso.FileExists(doss.Path & "\pythonw.exe") Then
          pythonw = doss.Path & "\pythonw.exe"
          Exit For
        End If
      Next
    End If
  Next
End If

If pythonw = "" Then
  MsgBox "Python est introuvable sur cette machine." & vbCrLf & vbCrLf & _
         "Installe Python depuis python.org, en cochant" & vbCrLf & _
         """Add python.exe to PATH"" pendant l'installation," & vbCrLf & _
         "puis relance ce fichier.", 48, "Xeneon Monitor"
  WScript.Quit 1
End If

' ------------------------------------------------------------------ '
'  LibreHardwareMonitor, en administrateur, s'il ne tourne pas deja
' ------------------------------------------------------------------ '
Dim lhm
lhm = trouverLHM(fso, sh, dossier)
If lhm <> "" Then
  If Not dejaLance(sh, "LibreHardwareMonitor.exe") Then
    On Error Resume Next
    sh.Run "powershell -NoProfile -Command ""Start-Process -FilePath '" & lhm & "' -Verb RunAs""", 0, True
    On Error GoTo 0
    WScript.Sleep 4000
  End If
Else
  ' on continue quand meme : le moniteur s'ouvrira, capteurs partiels
  WScript.Sleep 200
End If

' ------------------------------------------------------------------ '
'  Le serveur, sans fenetre
' ------------------------------------------------------------------ '
sh.Run """" & pythonw & """ """ & dossier & "\monitor.py""", 0, False

' ------------------------------------------------------------------ '
'  Attendre que le serveur reponde (au plus 30 s)
' ------------------------------------------------------------------ '
Dim http, ok, i
ok = False
For i = 1 To 30
  WScript.Sleep 1000
  On Error Resume Next
  Set http = CreateObject("MSXML2.ServerXMLHTTP.6.0")
  http.Open "GET", "http://127.0.0.1:8770/stats", False
  http.Send
  If http.Status = 200 Then ok = True
  On Error GoTo 0
  If ok Then Exit For
Next

If Not ok Then
  MsgBox "Le serveur de monitoring n'a pas repondu." & vbCrLf & vbCrLf & _
         "Ouvre une invite de commandes dans ce dossier et lance :" & vbCrLf & _
         "    python monitor.py" & vbCrLf & _
         "L'erreur exacte s'affichera.", 48, "Xeneon Monitor"
  WScript.Quit 1
End If

' ------------------------------------------------------------------ '
'  La fenetre d'affichage
' ------------------------------------------------------------------ '
sh.Run """" & pythonw & """ """ & dossier & "\viewer.py""", 0, False

WScript.Quit 0


' ================================================================== '
'  Fonctions utilitaires
' ================================================================== '

' Cherche un executable dans le PATH ; renvoie "" s'il est absent.
Function trouverDansPath(nom)
  Dim f, p
  trouverDansPath = ""
  On Error Resume Next
  p = sh.ExpandEnvironmentStrings("%PATH%")
  For Each f In Split(p, ";")
    If f <> "" Then
      If fso.FileExists(f & "\" & nom) Then
        trouverDansPath = f & "\" & nom
        Exit Function
      End If
    End If
  Next
  On Error GoTo 0
End Function

' Cherche LibreHardwareMonitor.exe : dossier du projet, puis installations
' habituelles. Renvoie "" si introuvable.
Function trouverLHM(fso, sh, dossier)
  Dim cand, c
  trouverLHM = ""
  cand = Array(dossier & "\LibreHardwareMonitor.exe", _
               dossier & "\LibreHardwareMonitor\LibreHardwareMonitor.exe", _
               sh.ExpandEnvironmentStrings("%PROGRAMFILES%") & "\LibreHardwareMonitor\LibreHardwareMonitor.exe", _
               sh.ExpandEnvironmentStrings("%PROGRAMFILES(X86)%") & "\LibreHardwareMonitor\LibreHardwareMonitor.exe", _
               sh.ExpandEnvironmentStrings("%USERPROFILE%") & "\LibreHardwareMonitor\LibreHardwareMonitor.exe")
  On Error Resume Next
  For Each c In cand
    If fso.FileExists(c) Then
      trouverLHM = c
      Exit Function
    End If
  Next
  On Error GoTo 0
End Function

' Vrai si le processus tourne deja.
Function dejaLance(sh, image)
  Dim fso2, out
  dejaLance = False
  On Error Resume Next
  Set fso2 = CreateObject("Scripting.FileSystemObject")
  out = sh.Exec("cmd /c tasklist /FI ""IMAGENAME eq " & image & """ /NH").StdOut.ReadAll
  If InStr(LCase(out), LCase(image)) > 0 Then dejaLance = True
  On Error GoTo 0
End Function
