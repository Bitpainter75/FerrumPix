Imports System
Imports System.Collections.ObjectModel
Imports System.ComponentModel
Imports System.IO
Imports FerrumPix.Services

Namespace Models

    Public Class FolderNode
        Implements INotifyPropertyChanged

        Public Event PropertyChanged As PropertyChangedEventHandler Implements INotifyPropertyChanged.PropertyChanged

        Public Property Name As String
        Public Property FullPath As String
        Public Property Children As ObservableCollection(Of FolderNode)
        Public Property ImageCount As Integer

        ''' <summary>Steht dieser Knoten als ZUSAETZLICHE Wurzel im Baum - also weil er ein
        ''' ueberwachter Katalogordner oder ein Favorit ist, und nicht der persoenliche Ordner oder
        ''' die Wurzel des Dateisystems?
        '''
        ''' Nur zum Wiedererkennen beim Abgleich: diese Wurzeln werden ausgetauscht, wenn sich die
        ''' Einstellungen oder die Favoriten aendern, und alles andere im Baum bleibt dabei stehen -
        ''' samt aufgeklappter Ordner.</summary>
        Public Property IsExtraRoot As Boolean

        Private _isExpanded As Boolean
        Private _childrenLoaded As Boolean
        Private _isOffline As Boolean
        Private _isFolderMissing As Boolean

        ''' <summary>Steht der Ordner nur noch im Katalog, weil sein Laufwerk nicht erreichbar ist
        ''' oder weil es ihn nicht mehr gibt (<see cref="IsFolderMissing"/>)? Dann steht er
        ''' abgesetzt im Baum (Symbol und Hinweis in der Akzentfarbe), seine Unterordner kommen aus
        ''' dem Katalog, und die Galerie zeigt ihn aus dem Katalog statt von der Platte (siehe
        ''' FolderListing). Nachgefuehrt bei jedem Einlesen der Unterordner und beim Oeffnen des
        ''' Ordners in der Galerie.</summary>
        Public Property IsOffline As Boolean
            Get
                Return _isOffline
            End Get
            Set(value As Boolean)
                If _isOffline = value Then Return
                _isOffline = value
                RaiseStateChanged()
            End Set
        End Property

        ''' <summary>Gibt es den Ordner auf einem erreichbaren Laufwerk nicht mehr (ausserhalb der
        ''' Anwendung geloescht)? Nur zusammen mit <see cref="IsOffline"/>; entscheidet ueber
        ''' Symbol und Hinweis.</summary>
        Public ReadOnly Property IsFolderMissing As Boolean
            Get
                Return _isOffline AndAlso _isFolderMissing
            End Get
        End Property

        ''' <summary>Nicht erreichbar wegen des Laufwerks: dann steht der Stecker da.</summary>
        Public ReadOnly Property IsDriveOffline As Boolean
            Get
                Return _isOffline AndAlso Not _isFolderMissing
            End Get
        End Property

        ''' <summary>Der Zustand aus <see cref="FolderListing"/>, in einem Schritt gesetzt.</summary>
        Public Property State As FolderState
            Get
                If Not _isOffline Then Return FolderState.Present
                Return If(_isFolderMissing, FolderState.Missing, FolderState.Unreachable)
            End Get
            Set(value As FolderState)
                Dim offline = value = FolderState.Unreachable OrElse value = FolderState.Missing
                Dim missing = value = FolderState.Missing
                If _isOffline = offline AndAlso _isFolderMissing = missing Then Return
                _isOffline = offline
                _isFolderMissing = missing
                RaiseStateChanged()
            End Set
        End Property

        ''' <summary>Der Hinweis am Zeichen hinter dem Namen. Hier und nicht im XAML: die Zeile
        ''' entsteht aus einer Vorlage, und deren feste Texte erreicht die Uebersetzung nicht
        ''' verlaesslich.</summary>
        Public ReadOnly Property OfflineTip As String
            Get
                Return If(_isOffline, FolderListing.ReasonText(_isFolderMissing), Nothing)
            End Get
        End Property

        Private Sub RaiseStateChanged()
            For Each propertyName In {NameOf(IsOffline), NameOf(IsFolderMissing), NameOf(IsDriveOffline), NameOf(State), NameOf(OfflineTip)}
                RaiseEvent PropertyChanged(Me, New PropertyChangedEventArgs(propertyName))
            Next
        End Sub

        Public Property IsExpanded As Boolean
            Get
                Return _isExpanded
            End Get
            Set(value As Boolean)
                If _isExpanded = value Then Return
                _isExpanded = value
                RaiseEvent PropertyChanged(Me, New PropertyChangedEventArgs(NameOf(IsExpanded)))
                If Not value Then Return
                If _loadsInBackground Then
                    ' Auch ein schon gelesener Zweig: seit dem letzten Mal kann ein anderes
                    ' Programm hier einen Ordner angelegt haben.
                    Dim ignored = RefreshChildrenAsync()
                Else
                    EnsureChildrenLoaded()
                End If
            End Set
        End Property

        Private _loadsInBackground As Boolean

        ''' <summary>Liest dieser Knoten seine Unterordner im Hintergrund? Gesetzt, sobald eine
        ''' Ansicht am Baum haengt (GalleryViewModel.UseBackgroundTreeLoading); neue Unterknoten
        ''' erben es. Ohne Ansicht gibt es nichts zum Anhalten, dann liest der Aufrufer sofort.
        '''
        ''' Es gilt fuer das Aufklappen und fuer die Wege auf "Async". <see cref="EnsureChildrenLoaded"/>
        ''' und <see cref="ReloadChildren"/> lesen immer sofort.</summary>
        Public Property LoadsInBackground As Boolean
            Get
                Return _loadsInBackground
            End Get
            Set(value As Boolean)
                If _loadsInBackground = value Then Return
                _loadsInBackground = value
                For Each child In Children
                    child.LoadsInBackground = value
                Next
            End Set
        End Property

        Public Sub New(folderPath As String)
            FullPath = folderPath
            Name = IO.Path.GetFileName(folderPath)
            If String.IsNullOrEmpty(Name) Then Name = folderPath
            Children = New BulkObservableCollection(Of FolderNode)()
            Children.Add(CreatePlaceholder())
        End Sub

        Public Sub New(displayName As String, folderPath As String)
            Me.Name = displayName
            FullPath = folderPath
            Children = New BulkObservableCollection(Of FolderNode)()
            Children.Add(CreatePlaceholder())
        End Sub

        Private Shared Function CreatePlaceholder() As FolderNode
            Dim ph As New FolderNode()
            ph.Name = "..."
            Return ph
        End Function

        Private Sub New()
            Children = New BulkObservableCollection(Of FolderNode)()
        End Sub

        Public Shared Property ShowHiddenFolders As Boolean = False

        ' Jedes Einlesen bekommt eine Nummer; nur das zuletzt begonnene darf die Unterknoten anfassen.
        ' Ein aelteres, das auf einer Freigabe haengen geblieben ist, setzte sonst einen alten Stand.
        Private _loadVersion As Integer
        Private _pendingLoad As Task

        ''' <summary>Sind die Unterordner schon eingelesen oder gerade dabei? Ein Knoten, der es nicht
        ''' ist, liest beim Aufklappen ohnehin neu und braucht kein Auffrischen.</summary>
        Public ReadOnly Property HasLoadedChildren As Boolean
            Get
                Return _childrenLoaded OrElse (_pendingLoad IsNot Nothing AndAlso Not _pendingLoad.IsCompleted)
            End Get
        End Property

        Public Sub EnsureChildrenLoaded()
            If _childrenLoaded Then Return
            LoadNow()
        End Sub

        ''' <summary>Wie <see cref="EnsureChildrenLoaded"/>, liest aber mit
        ''' <see cref="LoadsInBackground"/> im Hintergrund. Laeuft schon ein Einlesen, wartet der
        ''' Aufruf auf dieses. Aufzurufen auf dem Anzeigefaden.</summary>
        Public Function EnsureChildrenLoadedAsync() As Task
            If _childrenLoaded Then Return Task.CompletedTask
            If _pendingLoad IsNot Nothing AndAlso Not _pendingLoad.IsCompleted Then Return _pendingLoad
            Return ReloadChildrenAsync()
        End Function

        ''' <summary>Fuer Anklicken und Aufklappen: liest die direkten Unterordner neu, auch wenn sie
        ''' schon dastehen. Laeuft schon ein Einlesen, gilt dieses; schnelles Klicken staut auf einer
        ''' langsamen Freigabe so nichts auf. Aufzurufen auf dem Anzeigefaden.</summary>
        Public Function RefreshChildrenAsync() As Task
            If _pendingLoad IsNot Nothing AndAlso Not _pendingLoad.IsCompleted Then Return _pendingLoad
            Return ReloadChildrenAsync()
        End Function

        ''' <summary>Wie <see cref="ReloadChildren"/>, liest aber mit <see cref="LoadsInBackground"/>
        ''' im Hintergrund; bis dahin bleiben die vorhandenen Unterknoten stehen.</summary>
        Public Function ReloadChildrenAsync() As Task
            If Not _loadsInBackground Then
                LoadNow()
                Return Task.CompletedTask
            End If
            _loadVersion += 1
            _pendingLoad = LoadInBackgroundAsync(_loadVersion)
            Return _pendingLoad
        End Function

        Private Sub LoadNow()
            _loadVersion += 1
            _pendingLoad = Nothing
            _childrenLoaded = True
            ApplyListing(ReadListing(FullPath, ShowHiddenFolders))
        End Sub

        Private Async Function LoadInBackgroundAsync(version As Integer) As Task
            Dim folderPath = FullPath
            Dim showHidden = ShowHiddenFolders
            Dim listing = Await Task.Run(Function()
                                             Try
                                                 Return ReadListing(folderPath, showHidden)
                                             Catch ex As Exception
                                                 ' Niemand wartet auf das Aufklappen: der Fehler
                                                 ' kaeme sonst nirgends an.
                                                 DiagnosticLogService.LogException("FolderNode.Load", ex)
                                                 Return New ChildListing With {.State = FolderState.Present, .Entries = New List(Of FolderEntry)(), .Failed = True}
                                             End Try
                                         End Function)
            If version = _loadVersion Then
                _childrenLoaded = True
                ApplyListing(listing)
                Return
            End If
            ' Ueberholt. Wer auf dieses Einlesen wartet, will die Unterordner sehen: auf das neuere
            ' warten. Hat LoadNow ueberholt, stehen sie schon da und _pendingLoad ist leer.
            Dim newer = _pendingLoad
            If newer IsNot Nothing Then Await newer
        End Function

        ''' <summary>Liest die Unterordner neu und gleicht sie mit den vorhandenen Knoten ab.
        ''' Ein Ordner, der geblieben ist, behaelt seinen Knoten und damit Aufklappzustand und
        ''' geladene Unterordner; nur Neues kommt hinzu, Verschwundenes geht. Ein Neuaufbau
        ''' klappte bei jedem Nachladen alles darunter zu.</summary>
        Public Sub ReloadChildren()
            LoadNow()
        End Sub

        ''' <summary>"Aktualisieren" im Kontextmenue: dieser Ordner und alles, was darunter
        ''' aufgeklappt ist. Zugeklappte Unterordner, die schon einmal geladen waren, lesen beim
        ''' naechsten Aufklappen neu ein, statt hier jeden einzeln von der Platte zu holen; auf
        ''' einer Netzfreigabe waere das ein Lauf ueber alles, was je offen war.</summary>
        Public Async Function RefreshSubtreeAsync() As Task
            Await ReloadChildrenAsync()
            For Each child In Children.ToList()
                If child.IsExpanded Then
                    Await child.RefreshSubtreeAsync()
                Else
                    child._childrenLoaded = False
                End If
            Next
        End Function

        Private Structure ChildListing
            Public State As FolderState
            Public Entries As List(Of FolderEntry)
            ''' Der Ordner liess sich nicht lesen; Entries ist dann leer und sagt nichts aus.
            Public Failed As Boolean
            ''' Ein Lesefehler, der vergehen kann, kein fehlendes Recht.
            Public Transient As Boolean
        End Structure

        ''' <summary>Der lesende Teil: fragt Laufwerk, Platte und Katalog, fasst keinen Knoten an und
        ''' darf deshalb auf jedem Faden laufen.</summary>
        Private Shared Function ReadListing(folderPath As String, showHidden As Boolean) As ChildListing
            If String.IsNullOrEmpty(folderPath) Then
                Return New ChildListing With {.State = FolderState.Present, .Entries = New List(Of FolderEntry)()}
            End If
            ' ZUERST die Frage nach dem Laufwerk, DANN die Platte (FolderListing). Liegt der Ordner
            ' auf einem nicht erreichbaren Laufwerk oder gibt es ihn nicht mehr, kennt nur der
            ' Katalog seine Unterordner, und ein Blick auf die Platte zeigte bestenfalls einen
            ' leeren Einhaengeort, schlimmstenfalls haengt er.
            Dim ownState = FolderListing.StateOf(folderPath)
            Dim wanted As List(Of FolderEntry)
            Dim failed = False, transient = False
            Try
                ' Die Kinder eines erreichbaren Ordners kommen von der Platte, dazu die, die nur
                ' noch der Katalog kennt (abgezogenes Laufwerk, geloeschter Ordner); jedes mit
                ' seinem eigenen Zustand, unter /mnt etwa ist jeder Eintrag ein eigener Einhaengeort.
                wanted = FolderListing.ListSubfolders(folderPath, ownState, showHidden)
            Catch ex As UnauthorizedAccessException
                wanted = New List(Of FolderEntry)()
                failed = True
            Catch ex As IOException
                wanted = New List(Of FolderEntry)()
                failed = True
                transient = True
            End Try
            Return New ChildListing With {.State = ownState, .Entries = wanted, .Failed = failed, .Transient = transient}
        End Function

        ''' <summary>Der schreibende Teil, auf dem Anzeigefaden: gleicht die Unterknoten mit dem
        ''' gelesenen Stand ab.</summary>
        Private Sub ApplyListing(listing As ChildListing)
            If String.IsNullOrEmpty(FullPath) Then
                Children.Clear()
                Return
            End If
            State = listing.State
            Dim wanted = listing.Entries

            ' Steht noch kein echter Ordner da, kommen alle in EINEM Schritt: einzeln eingefuegt baute
            ' die Ansicht bei tausenden Unterordnern nach jedem neu auf.
            If Not Children.Any(Function(c) Not String.IsNullOrEmpty(c.FullPath)) Then
                If Children.Count = 0 AndAlso wanted.Count = 0 Then Return
                ' Ein voruebergehender Lesefehler: der Platzhalter bleibt, der Ordner saehe sonst leer aus.
                If listing.Transient Then
                    _childrenLoaded = False
                    Return
                End If
                DirectCast(Children, BulkObservableCollection(Of FolderNode)).ReplaceAll(wanted.Select(Function(w) CreateChild(w)).ToList())
                Return
            End If

            ' Ein Aussetzer beim Neulesen (eine Freigabe antwortet kurz nicht) raeumt den Zweig nicht
            ' leer: was dasteht, bleibt bis zum naechsten gelungenen Lesen.
            If listing.Failed Then Return

            ' Platzhalter und verschwundene Ordner heraus, dann in der Reihenfolge der Liste
            ' verschieben oder neu einsetzen.
            Dim wantedSet = New HashSet(Of String)(wanted.Select(Function(w) w.Path), PathIdentity.Comparer)
            For i = Children.Count - 1 To 0 Step -1
                Dim childPath = Children(i).FullPath
                If String.IsNullOrEmpty(childPath) OrElse Not wantedSet.Contains(childPath) Then Children.RemoveAt(i)
            Next
            Dim known As New Dictionary(Of String, FolderNode)(PathIdentity.Comparer)
            For Each child In Children
                known(child.FullPath) = child
            Next
            For i = 0 To wanted.Count - 1
                Dim target = wanted(i)
                Dim existing As FolderNode = Nothing
                If Not known.TryGetValue(target.Path, existing) Then
                    Children.Insert(i, CreateChild(target))
                Else
                    existing.State = target.State
                    If Children(i) IsNot existing Then Children.Move(Children.IndexOf(existing), i)
                End If
            Next
        End Sub

        Private Function CreateChild(entry As FolderEntry) As FolderNode
            Return New FolderNode(entry.Path) With {.State = entry.State, .LoadsInBackground = _loadsInBackground}
        End Function
    End Class

End Namespace
