Imports System.Windows.Input

Namespace Models
    ''' <summary>Eine Ebene des Pfads in der Fensterleiste der Galerie.</summary>
    Public Class BreadcrumbItem
        Public Property Name As String = ""
        Public Property FullPath As String = ""
        ''' <summary>Der offene Ordner selbst: steht am Ende und ist nicht klickbar.</summary>
        Public Property IsCurrent As Boolean
        ''' <summary>Vor der obersten Ebene steht kein Pfeil.</summary>
        Public Property HasSeparator As Boolean
        Public Property OpenCommand As ICommand
    End Class
End Namespace
