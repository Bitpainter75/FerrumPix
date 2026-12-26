Imports System
Imports System.Collections.Generic

Namespace Services

    ''' <summary>Die Zeichen und Knoepfe auf einer Galeriekachel und einer Listenzeile, und wann jedes
    ''' erscheint: "Always", "Hover" (erst beim Ueberfahren) oder "Never".
    '''
    ''' GESPEICHERT sind je Zeichen zwei Schalter in AppSettings: ob es das Zeichen ueberhaupt gibt und
    ''' ob es immer zu sehen ist. Einige davon standen schon in den Einstellungen, bevor es die drei
    ''' Stufen gab, und behalten Namen und Bedeutung. Eine bestehende Datei gilt damit ohne Umrechnung
    ''' weiter; was in ihr fehlt, hat den Werkswert, und der entspricht dem gewohnten Verhalten.</summary>
    Public NotInheritable Class TileMarks

        Private Sub New()
        End Sub

        Public Const Always As String = "Always"
        Public Const Hover As String = "Hover"
        Public Const Never As String = "Never"

        Public Const RatingStars As String = "RatingStars"
        Public Const FavoriteButton As String = "FavoriteButton"
        Public Const QuickActions As String = "QuickActions"
        Public Const SelectionBadge As String = "SelectionBadge"
        Public Const MetadataBadges As String = "MetadataBadges"
        Public Const EditedBadge As String = "EditedBadge"
        Public Const PickBadge As String = "PickBadge"
        Public Const PlayButton As String = "PlayButton"
        Public Const StackBadge As String = "StackBadge"
        Public Const OfflineBadge As String = "OfflineBadge"
        Public Const SeriesSharpness As String = "SeriesSharpness"

        ''' <summary>Alle Zeichen in der Reihenfolge der Einstellungsseite.</summary>
        Public Shared ReadOnly Property All As IReadOnlyList(Of String) = {
            RatingStars, FavoriteButton, QuickActions, SelectionBadge, MetadataBadges, EditedBadge,
            PickBadge, PlayButton, StackBadge, OfflineBadge, SeriesSharpness}

        ''' <summary>Die Stufe aller Zeichen aus den Einstellungen.</summary>
        Public Shared Function Read(settings As AppSettings) As Dictionary(Of String, String)
            Dim result As New Dictionary(Of String, String)(StringComparer.Ordinal)
            For Each mark In All
                Dim stored = Switches(settings, mark)
                result(mark) = If(Not stored.Shown, Never, If(stored.AlwaysVisible, Always, Hover))
            Next
            Return result
        End Function

        ''' <summary>Schreibt die Stufen in die Einstellungen. Bei "Nie" steht der zweite Schalter auf
        ''' seinem Werkswert, damit dieselbe Stufe immer gleich in der Datei steht.</summary>
        Public Shared Sub Write(settings As AppSettings, levels As IReadOnlyDictionary(Of String, String))
            Dim factory As New AppSettings()
            For Each mark In All
                Dim level As String = Nothing
                If Not levels.TryGetValue(mark, level) Then Continue For
                Dim shown = level <> Never
                Store(settings, mark, shown, If(shown, level = Always, Switches(factory, mark).AlwaysVisible))
            Next
        End Sub

        Private Shared Function Switches(s As AppSettings, mark As String) As (Shown As Boolean, AlwaysVisible As Boolean)
            Select Case mark
                Case RatingStars : Return (s.GalleryShowRatingStars, s.GalleryRatingBadgesAlwaysVisible)
                Case FavoriteButton : Return (s.GalleryShowFavoriteButton, s.GalleryFavoriteBadgeAlwaysVisible)
                Case QuickActions : Return (s.GalleryShowQuickActions, s.GalleryQuickActionsAlwaysVisible)
                Case SelectionBadge : Return (s.GalleryShowSelectionBadge, s.GallerySelectionBadgeAlwaysVisible)
                Case MetadataBadges : Return (s.GalleryShowMetadataBadges, s.GalleryMetadataBadgesAlwaysVisible)
                Case EditedBadge : Return (s.GalleryEditedBadge, s.GalleryEditedBadgeAlwaysVisible)
                Case PickBadge : Return (s.GalleryPickBadge, s.GalleryPickBadgeAlwaysVisible)
                Case PlayButton : Return (s.GalleryShowPlayButton, s.GalleryPlayButtonAlwaysVisible)
                Case StackBadge : Return (s.GalleryShowStackBadge, s.GalleryStackBadgeAlwaysVisible)
                Case OfflineBadge : Return (s.GalleryShowOfflineBadge, s.GalleryOfflineBadgeAlwaysVisible)
                Case SeriesSharpness : Return (s.GalleryShowSeriesSharpness, s.GallerySeriesSharpnessAlwaysVisible)
                Case Else : Throw New ArgumentOutOfRangeException(NameOf(mark))
            End Select
        End Function

        Private Shared Sub Store(s As AppSettings, mark As String, shown As Boolean, alwaysVisible As Boolean)
            Select Case mark
                Case RatingStars
                    s.GalleryShowRatingStars = shown
                    s.GalleryRatingBadgesAlwaysVisible = alwaysVisible
                Case FavoriteButton
                    s.GalleryShowFavoriteButton = shown
                    s.GalleryFavoriteBadgeAlwaysVisible = alwaysVisible
                Case QuickActions
                    s.GalleryShowQuickActions = shown
                    s.GalleryQuickActionsAlwaysVisible = alwaysVisible
                Case SelectionBadge
                    s.GalleryShowSelectionBadge = shown
                    s.GallerySelectionBadgeAlwaysVisible = alwaysVisible
                Case MetadataBadges
                    s.GalleryShowMetadataBadges = shown
                    s.GalleryMetadataBadgesAlwaysVisible = alwaysVisible
                Case EditedBadge
                    s.GalleryEditedBadge = shown
                    s.GalleryEditedBadgeAlwaysVisible = alwaysVisible
                Case PickBadge
                    s.GalleryPickBadge = shown
                    s.GalleryPickBadgeAlwaysVisible = alwaysVisible
                Case PlayButton
                    s.GalleryShowPlayButton = shown
                    s.GalleryPlayButtonAlwaysVisible = alwaysVisible
                Case StackBadge
                    s.GalleryShowStackBadge = shown
                    s.GalleryStackBadgeAlwaysVisible = alwaysVisible
                Case OfflineBadge
                    s.GalleryShowOfflineBadge = shown
                    s.GalleryOfflineBadgeAlwaysVisible = alwaysVisible
                Case SeriesSharpness
                    s.GalleryShowSeriesSharpness = shown
                    s.GallerySeriesSharpnessAlwaysVisible = alwaysVisible
                Case Else
                    Throw New ArgumentOutOfRangeException(NameOf(mark))
            End Select
        End Sub

    End Class

End Namespace
