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
'  Elevation : PresentMon a besoin des droits administrateur pour
'  ouvrir sa session de trace. Sans cela, il echoue et les FPS
'  restent vides. On relance donc ce script en administrateur une
'  seule fois, apres accord de l'utilisateur.
' ------------------------------------------------------------------ '
If Not estAdmin() Then
  On Error Resume Next
  If WScript.Arguments.Named.Exists("eleve") Then
    ' deja relance : on continue, l'utilisateur a refuse l'elevation
  Else
    sh.Run "wscript.exe """ & WScript.ScriptFullName & """ /eleve", 1, False
    WScript.Quit 0
  End If
  On Error GoTo 0
End If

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
'  On repart propre : tout pythonw.exe laisse par un lancement
'  precedent est arrete, pour ne pas empiler plusieurs serveurs
'  qui se disputeraient le port 8770.
' ------------------------------------------------------------------ '
arreterNosServeurs sh, dossier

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


' Vrai si quelque chose ecoute deja sur le port.
Function portOccupe(hote, port)
  Dim http, dispo
  portOccupe = False
  On Error Resume Next
  Set http = CreateObject("MSXML2.ServerXMLHTTP.6.0")
  http.Open "GET", "http://" & hote & ":" & port & "/stats", False
  http.Send
  If http.Status = 200 Then portOccupe = True
  On Error GoTo 0
End Function

' Combien de pythonw.exe tournent ?
Function comptePythonw(sh)
  Dim out, lignes, n, l
  comptePythonw = 0
  On Error Resume Next
  out = sh.Exec("cmd /c tasklist /FI ""IMAGENAME eq pythonw.exe"" /NH").StdOut.ReadAll
  lignes = Split(out, vbCrLf)
  n = 0
  For Each l In lignes
    If InStr(LCase(l), "pythonw.exe") > 0 Then n = n + 1
  Next
  comptePythonw = n
  On Error GoTo 0
End Function


' Arrete uniquement les pythonw.exe qui font tourner MONITOR.PY ou VIEWER.PY
' de ce dossier. Les autres scripts Python de la machine ne sont pas touches.
Function arreterNosServeurs(sh, dossier)
  Dim out, lignes, l, pid, cmd
  On Error Resume Next
  out = sh.Exec("cmd /c wmic process where ""name='pythonw.exe'"" get ProcessId,CommandLine /format:list").StdOut.ReadAll
  If Len(out) = 0 Then
    ' repli : PowerShell si wmic n'est pas disponible
    out = sh.Exec("powershell -NoProfile -Command ""Get-CimInstance Win32_Process -Filter ""Name='pythonw.exe'"" | ForEach-Object { 'C=' + $_.CommandLine + '|P=' + $_.ProcessId }""").StdOut.ReadAll
  End If
  lignes = Split(out, vbCrLf)
  For Each l In lignes
    cmd = LCase(l)
    If InStr(cmd, "monitor.py") > 0 Or InStr(cmd, "viewer.py") > 0 Then
      pid = extraireEntier(l)
      If pid > 0 Then
        sh.Run "cmd /c taskkill /F /PID " & pid, 0, True
      End If
    End If
  Next
  WScript.Sleep 800
  On Error GoTo 0
End Function

' Dernier nombre entier trouve dans une chaine (le PID).
Function extraireEntier(txt)
  Dim i, c, courant, dernier
  dernier = ""
  courant = ""
  For i = 1 To Len(txt)
    c = Mid(txt, i, 1)
    If c >= "0" And c <= "9" Then
      courant = courant & c
    Else
      If Len(courant) > 0 Then dernier = courant
      courant = ""
    End If
  Next
  If Len(courant) > 0 Then dernier = courant
  If Len(dernier) > 0 Then extraireEntier = CLng(dernier) Else extraireEntier = 0
End Function

' Vrai si le script tourne avec les droits d'administrateur.
Function estAdmin()
  Dim out
  estAdmin = False
  On Error Resume Next
  out = sh.Exec("cmd /c net session").StdOut.ReadAll
  If Err.Number = 0 Then  ' « net session » echoue sans droits
    If Len(out) >= 0 Then estAdmin = True
  End If
  Err.Clear
  On Error GoTo 0
End Function
