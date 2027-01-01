Imports System
Imports System.Collections.Concurrent
Imports System.Collections.Generic
Imports System.IO
Imports System.Linq
Imports System.Security.Cryptography
Imports System.Text
Imports System.Xml
Imports System.Xml.Linq

Namespace Services

    ''' <summary>
    ''' Rezept-Begleitdatei ("foto.cr2" -> "foto.cr2.fpxmp", "foto.psd" -> "foto.psd.fpxmp",
    ''' "foto.jpg" -> "foto.jpg.fpxmp"). Gebaut fuer die NUR LESBAREN Formate RAW und PSD; seit der
    ''' Einstellung "neben dem Bild speichern" traegt sie auch das Rezept von JPG, PNG, WebP und den
    ''' nicht ueber das Original schreibbaren Rasterformaten (TIFF, HEIC/AVIF, JPEG XL, BMP, GIF).
    ''' Welche Frage wofuer gilt, steht bei IsReadOnlyFormat, HasRecipeBeside, SavesRecipeBeside und
    ''' WritesRecipe. Katalogdaten traegt sie nur bei RAW und PSD. Am XMP-Sidecar-Konzept
    ''' orientiert (kleine XML-Datei NEBEN dem Original, wird beim Oeffnen automatisch geladen und
    ''' beim Verlassen aktualisiert), aber ein EIGENES Format - die Reglermodelle sind nicht
    ''' Adobe-kompatibel, ein echtes XMP wuerde nur so tun als ob.
    '''
    ''' Inhalt: eine XML-Huelle (Version, Quelldatei, Zeitstempel) mit dem Rezept-JSON des
    ''' .fpx-Formats als CDATA sowie Bewertung, Favorit, Farbetikett und Stichwoertern aus dem Katalog. Bewusst
    ''' KEINE eigene XML-Abbildung aller Regler: die JSON-Regeln aus FpxService sind
    ''' konstruktorbasiert erprobt (VB kann keine JsonConverter schreiben), und beide Formate
    ''' koennen so nie auseinanderdriften.
    '''
    ''' Grenzen (bewusst): gebackene Pixel-Bearbeitungen (Pinsel/Radierer/Retusche/gerasterte
    ''' Ebenen) stecken im ARBEITSBILD, nicht im Rezept. Auch Objekte gehoeren in eine .fpx:
    ''' externe Bild-Assets wuerden im Sidecar nur ueber absolute Pfade referenziert und nicht wie
    ''' im .fpx-Buendel eingebettet. Der Editor bietet den Sidecar-Speicherweg deshalb nur fuer
    ''' reine Entwicklungseinstellungen an.
    '''
    ''' Der Sidecar ist NICHT abschaltbar (die Einstellung dafuer ist entfallen): fuer
    ''' RAW und PSD ist er der EINZIGE Weg, eine Bearbeitung zu behalten, ohne die Quelldatei zu
    ''' zerstoeren - beide Formate koennen wir nicht schreiben. Ein Schalter dafuer hiess in der
    ''' Praxis "Bearbeitung stillschweigend wegwerfen", und er liess Viewer und Editor
    ''' auseinanderlaufen: der Viewer las den Sidecar bedingungslos, der Editor nur bei aktiver
    ''' Einstellung, womit dieselbe Datei je nach Ansicht anders gedreht aussah.
    ''' </summary>
    Partial Public NotInheritable Class RawSidecarService

        Private Sub New()
        End Sub

        ''' <summary>Die NUR LESBAREN Formate: RAW und PSD/PSB (siehe die Schreibsperre in
        ''' ImageProcessor.SaveImage). Nur sie tragen Katalogdaten (Sterne, Etikett, Stichwoerter,
        ''' Beschreibung) in der .fpxmp, nur sie haben Varianten, und ein Serverbild dieser Formate
        ''' wird nie durch einen Render ersetzt.
        '''
        ''' NICHT die Frage, ob ein Rezept daneben liegt oder dorthin gespeichert wird: dafuer gibt
        ''' es <see cref="HasRecipeBeside"/>, <see cref="SavesRecipeBeside"/> und
        ''' <see cref="WritesRecipe"/>. Bis zur Einstellung "neben dem Bild speichern" hiess diese
        ''' Funktion IsSidecarFormat und trug beide Bedeutungen.</summary>
        Public Shared Function IsReadOnlyFormat(path As String) As Boolean
            If String.IsNullOrWhiteSpace(path) Then Return False
            ' Auch fuer den Schluessel einer Variante: gefragt ist das Format der Datei dahinter.
            Dim file = VariantKey.FileOf(path)
            Return RawPreviewService.IsSupportedRaw(file) OrElse PsdPreviewService.IsSupportedPsd(file)
        End Function

        ''' <summary>Rasterformate, die neben sich ein Rezept tragen koennen. Ausgenommen bleiben
        ''' .fpx (traegt sein Rezept selbst), SVG, ICO samt Mauszeiger (.cur), Video und PDF. .jpe,
        ''' .jfif und .jps sind JPEG, .apng ist PNG, lassen sich aber nicht an Ort und Stelle schreiben
        ''' (CanEncodeToTargetExtension); ihr Speichern geht deshalb wie bei TIFF immer ins Rezept,
        ''' ebenso bei .wbmp, fuer das es keinen Encoder gibt, und bei JPEG 2000. EXR, Radiance HDR
        ''' und TIFF mit Gleitkomma stehen nicht hier: sie gehen den RAW-Weg (IsReadOnlyFormat).</summary>
        Private Shared ReadOnly RecipeRasterExtensions As String() = {
            ".jpg", ".jpeg", ".jpe", ".jfif", ".jps", ".png", ".apng", ".webp", ".tif", ".tiff",
            ".heic", ".heif", ".hif", ".avif", ".jxl", ".bmp", ".wbmp", ".gif",
            ".jp2", ".j2k", ".jph", ".j2c", ".jpc", ".jpf", ".jhc"}

        ''' <summary>Kann diese Datei ein Rezept in einer .fpxmp neben sich haben? RAW, PSD und die
        ''' Rasterformate aus <see cref="RecipeRasterExtensions"/>.</summary>
        Public Shared Function IsRecipeFormat(path As String) As Boolean
            If String.IsNullOrWhiteSpace(path) Then Return False
            If IsReadOnlyFormat(path) Then Return True
            Dim file = VariantKey.FileOf(path)
            Return RecipeRasterExtensions.Contains(System.IO.Path.GetExtension(file).ToLowerInvariant())
        End Function

        ''' <summary>Liegt neben dieser Datei ein Rezept, das beim Lesen eingerechnet wird? GILT FUER
        ''' JEDES REZEPTFORMAT UND UNABHAENGIG VON DER EINSTELLUNG: wer von "neben dem Bild" auf "in
        ''' die Datei" umstellt, sieht seine Bearbeitungen weiter. Nur so bleibt das Umlegen folgenlos.
        ''' Fragen danach Editor (Oeffnen, Blaettern), Betrachter, Kachel, Ausgabe, Stapel, Kopieren
        ''' und der Vermerk "bearbeitet".</summary>
        Public Shared Function HasRecipeBeside(path As String) As Boolean
            Return IsRecipeFormat(path) AndAlso Exists(path)
        End Function

        ''' <summary>Wie <see cref="HasRecipeBeside"/>, sagt aber auch dann Ja, wenn sich der Ordner nur
        ''' gerade nicht befragen laesst. Fuer Wege, die ein Bild OHNE Rezept weitergeben wollen und
        ''' danach nicht mehr nachsehen. Nicht fuer Kacheln: eine fehlende Datei kostet hier eine
        ''' Ausnahme.</summary>
        Public Shared Function MayHaveRecipeBeside(path As String) As Boolean
            Return IsRecipeFormat(path) AndAlso ProbeSidecar(SidecarPathFor(path)) <> SidecarReadResult.Missing
        End Function

        ''' <summary>Geht "Speichern" im Editor fuer diese Datei ins Rezept daneben statt in die Datei?
        ''' Ja fuer RAW und PSD, fuer jedes Rasterformat, das sich nicht ueber das Original schreiben
        ''' laesst (TIFF, HEIC/AVIF, JPEG XL, BMP, GIF), und fuer JPG, PNG und WebP mit der
        ''' Einstellung "neben dem Bild speichern" (AppSettings.SaveEditsBesideOriginal).
        '''
        ''' Arbeitskopien vom Server bleiben dabei, wie sie waren (nur RAW und PSD): ihre Begleitdatei
        ''' laege im Temp-Ordner und waere beim naechsten Aufraeumen fort. Den Weg zum Server kennt
        ''' fuer andere Formate noch niemand.
        '''
        ''' UNABHAENGIG VON DER EINSTELLUNG auch fuer ein JPEG mit angehaengtem Film (Motion Photo)
        ''' oder mit Gain Map (JpegAttachmentService.LosesAttachment): neu kodiert wuerde nur das
        ''' Bild, was dahinter haengt, ginge still verloren. Gefragt wird die Datei selbst, zuletzt
        ''' und nur, wenn die Einstellung nicht ohnehin Ja sagt.</summary>
        ''' <param name="search">Nur im Hintergrund, siehe JpegAttachmentService.HasGainMap.</param>
        Public Shared Function SavesRecipeBeside(path As String, Optional search As Boolean = False) As Boolean
            If Not IsRecipeFormat(path) Then Return False
            If IsReadOnlyFormat(path) Then Return True
            Dim file = VariantKey.FileOf(path)
            If ImmichService.IsImmichTempPath(file) OrElse NextcloudService.IsNextcloudTempPath(file) Then Return False
            If Not ImageProcessor.CanEncodeToTargetExtension(file) Then Return True
            If AppSettingsService.Load().SaveEditsBesideOriginal Then Return True
            Return JpegAttachmentService.LosesAttachment(file, search)
        End Function

        ''' <summary>Die Frage der "leichten" Schreiber, die eine Bearbeitung auf eine Datei legen,
        ''' ohne sie zu oeffnen (Drehen im Betrachter, Anpassungen einfuegen, "Anpassungen anwenden"
        ''' mit Ueberschreiben, die Rahmen-Uebertragung): ins Rezept, wenn "Speichern" dorthin geht
        ''' ODER schon eines daneben liegt. Ein JPG mit Rezept bekommt also auch bei "in die Datei"
        ''' keine Drehung in die Pixel, deren Zuschnitt im Rezept dann verrutscht waere.</summary>
        ''' <param name="search">Siehe <see cref="SavesRecipeBeside"/>.</param>
        Public Shared Function WritesRecipe(path As String, Optional search As Boolean = False) As Boolean
            Return SavesRecipeBeside(path, search) OrElse HasRecipeBeside(path)
        End Function

        ''' <summary>Entfernt das Rezept einer Datei, deren Bildpunkte gerade MIT diesem Rezept neu
        ''' geschrieben wurden (Speichern in die Datei, Stapel mit Ueberschreiben). Der gewoehnliche Weg
        ''' ist <see cref="BakedRecipe"/>, zusammen mit dem Ersetzen des Bildes; hier bleibt, was danach
        ''' noch daneben liegt. Sonst laege derselbe Zuschnitt auf den Pixeln und noch einmal im Rezept.
        ''' Nur fuer Formate, die keine
        ''' Katalogdaten in der .fpxmp tragen: dort steht ausser Rezept und Vermerken nichts darin,
        ''' die ganze Datei geht also weg, der Vermerk "bearbeitet" mit ihr. RAW und PSD werden nie
        ''' neu geschrieben und behalten ihre Begleitdatei immer (False). Fehlt sie, ist das kein
        ''' Fehler (True).
        '''
        ''' GELOESCHT WIRD NUR, WAS SICH LESEN LAESST. Eine unlesbare Datei steckt nicht in den
        ''' Bildpunkten, niemand hat ihre Bearbeitung gesehen: sie wird unter dem ersten freien Namen aus
        ''' <see cref="OtherVersionPaths"/> beiseitegelegt (<paramref name="setAsidePath"/>). Ist keiner
        ''' frei, bleibt sie liegen (False). <paramref name="keepAside"/> legt sie auch dann beiseite,
        ''' wenn sie jetzt lesbar ist: der Editor hat das Bild ohne sie geoeffnet.
        '''
        ''' <paramref name="bakedFrom"/> ist der Stand, aus dem das eingerechnete Rezept kam
        ''' (<see cref="ReadStamp"/> vor dem Lesen). Steht inzwischen ein anderes Rezept in der Datei,
        ''' steckt es nicht in den Bildpunkten und wird ebenso beiseitegelegt. Ohne ihn (Nothing) wird
        ''' nicht verglichen.
        '''
        ''' ERST UMBENENNEN, DANN VERGLEICHEN: die Sperre gilt nur auf diesem Rechner. Ein zweiter auf
        ''' derselben Freigabe kann bis zuletzt ein neues Rezept hinlegen; verglichen und geloescht wird
        ''' deshalb die umbenannte Datei, die er nicht mehr trifft. Endet das Programm dazwischen, liegt
        ''' sie unter einem der Namen aus <see cref="OtherVersionPaths"/> und wandert mit dem Bild.
        ''' Nur wenn nachweislich alle Namen belegt sind, wird an Ort und Stelle verglichen und
        ''' geloescht: liegen bleiben darf das eigene Rezept nicht, es wirkte sonst ein zweites Mal.
        ''' GRENZE: schreibt der zweite Rechner dort genau zwischen Vergleich und Loeschen, geht sein
        ''' Rezept verloren. Scheitert dagegen das Umbenennen auf einen freien Namen, bleibt die Datei
        ''' liegen (False).
        '''
        ''' False mit <paramref name="setAsidePath"/>: das Rezept wirkt nicht mehr, liess sich unter
        ''' diesem Namen aber nicht loeschen.</summary>
        Public Shared Function TryRemoveRecipe(path As String, Optional keepAside As Boolean = False,
                                               Optional ByRef setAsidePath As String = Nothing,
                                               Optional bakedFrom As SidecarStamp = Nothing) As Boolean
            setAsidePath = Nothing
            If String.IsNullOrWhiteSpace(path) OrElse IsReadOnlyFormat(path) Then Return False
            CatalogFileBatch.Settle(path)
            Dim sidecar = SidecarPathFor(path)
            SyncLock _writeLock
                Try
                    Using crossLock = LockAcrossProcesses(path)
                        If crossLock Is Nothing Then Return False
                        If ProbeSidecar(sidecar) <> SidecarReadResult.Missing Then
                            If keepAside OrElse HasUnreadableRecipe(VariantKey.FileOf(path)) OrElse
                               RecipeChangedSince(path, bakedFrom) Then
                                setAsidePath = SetAsideSidecar(path)
                                If setAsidePath Is Nothing Then Return False
                            Else
                                Dim moved = SetAsideSidecar(path, mayUseReserve:=True)
                                ' Ein Name, der sich nicht befragen laesst, gilt nicht als belegt.
                                If moved Is Nothing AndAlso
                                   Not OtherVersionPaths(path).All(Function(candidate) ProbeSidecar(candidate) = SidecarReadResult.Read) Then Return False
                                ForgetDisplayFacts(sidecar)
                                Dim found = CaptureStampOf(If(moved, sidecar), path)
                                Dim foreign = IsForeignRecipe(found, bakedFrom)
                                If moved Is Nothing Then
                                    If foreign Then Return False
                                    File.Delete(sidecar)
                                ElseIf foreign Then
                                    setAsidePath = moved
                                Else
                                    Try
                                        File.Delete(moved)
                                    Catch
                                        setAsidePath = moved
                                        Throw
                                    End Try
                                End If
                                ' Kam waehrenddessen ein neues Rezept, gehoert es zum alten Bild.
                                If ProbeSidecar(sidecar) <> SidecarReadResult.Missing Then
                                    setAsidePath = SetAsideSidecar(path)
                                    If setAsidePath Is Nothing Then Return False
                                End If
                            End If
                        End If
                        ForgetDisplayFacts(sidecar)
                        Return True
                    End Using
                Catch ex As Exception
                    DiagnosticLogService.LogException("Sidecar.RemoveRecipe", ex)
                    Return False
                End Try
            End SyncLock
        End Function

        ''' <summary>Traegt die Begleitdatei jetzt ein anderes Rezept als im Stand
        ''' <paramref name="stamp"/>? Ein anderer Vermerk allein zaehlt nicht. False ohne Stand und ohne
        ''' Rezept auf der Platte. Verglichen wird der Inhalt, nicht der Schluessel des Standes: nach
        ''' einem Umbenennen gilt er unter dem neuen Namen weiter.</summary>
        Public Shared Function RecipeChangedSince(path As String, stamp As SidecarStamp) As Boolean
            If stamp Is Nothing OrElse String.IsNullOrWhiteSpace(path) Then Return False
            Return RecipeDiffers(CaptureStamp(path), stamp)
        End Function

        ''' <summary>Der Vergleich hinter <see cref="RecipeChangedSince"/>.</summary>
        Private Shared Function RecipeDiffers(disk As SidecarStamp, stamp As SidecarStamp) As Boolean
            If stamp Is Nothing OrElse Not disk.Exists OrElse disk.RecipeKey Is Nothing OrElse stamp.SameContentAs(disk) Then Return False
            Return String.Equals(disk.RecipeKey, UnknownRecipe, StringComparison.Ordinal) OrElse
                   Not String.Equals(disk.RecipeKey, stamp.RecipeKey, StringComparison.Ordinal)
        End Function

        ''' <summary>Liegt neben dieser Datei eine Bearbeitung, die beiseite muss, wenn ein ANDERES Bild
        ''' die Datei ersetzt? Jedes Rezept, auch ein nicht lesbares, und jede Variante; nicht eine
        ''' Begleitdatei, die nur Katalogdaten traegt.</summary>
        Public Shared Function HasRecipeToSetAside(path As String) As Boolean
            If Not IsRecipeFormat(path) Then Return False
            Dim file = VariantKey.FileOf(path)
            Dim disk = CaptureStamp(file)
            Return disk.Exists AndAlso (disk.RecipeKey IsNot Nothing OrElse ReadVariants(file).Count > 0)
        End Function

        ''' <summary>Legt die Bearbeitung einer Datei beiseite, deren Bild gerade durch ein anderes
        ''' ersetzt wurde (Speichern unter, Export ueber eine vorhandene Datei): sie gehoert zum alten
        ''' Bild und laege sonst auf den neuen Bildpunkten. Geloescht wird nie etwas. True, wenn danach
        ''' keine fremde Bearbeitung mehr daneben liegt. Vorher fragen: <see cref="CanSetAsideRecipe"/>.
        ''' Das eigentliche Beiseitelegen geschieht schon beim Ersetzen
        ''' (<see cref="ReplaceImageSettingRecipeAside"/>); hier bleibt nur, was ein anderer Rechner
        ''' waehrenddessen hinlegte.</summary>
        Public Shared Function TrySetAsideReplacedRecipe(path As String) As Boolean
            CatalogFileBatch.Settle(path)
            SyncLock _writeLock
                Try
                    If Not MayHaveRecipeBeside(path) Then Return True
                    Using crossLock = LockAcrossProcesses(path)
                        If crossLock Is Nothing Then Return False
                        If Not HasRecipeToSetAside(path) Then Return True
                        If SetAsideSidecar(path) Is Nothing Then Return False
                        ForgetDisplayFacts(SidecarPathFor(path))
                        Return True
                    End Using
                Catch ex As Exception
                    DiagnosticLogService.LogException("Sidecar.SetAsideReplaced", ex)
                    Return False
                End Try
            End SyncLock
        End Function

        ''' <summary>Die Namen, neben denen eine Bearbeitung beiseite muss, wenn nach
        ''' <paramref name="targetPath"/> geschrieben wird: das Ziel selbst und, ist es ein Verweis, die Datei
        ''' dahinter. Schreibt ein Bild unter einem zweiten Namen ueber sich selbst, ist
        ''' <paramref name="ownPath"/> der Name, neben dem seine eigene Bearbeitung liegt; die steckt in den
        ''' neuen Bildpunkten und wird eigens geraeumt (<see cref="TryRemoveRecipe"/>).</summary>
        Friend Shared Function ReplacedRecipePaths(targetPath As String, Optional ownPath As String = Nothing) As List(Of String)
            Dim paths As New List(Of String) From {targetPath}
            Try
                paths.Add(ImageProcessor.ResolveWriteTarget(targetPath))
            Catch ex As IOException
                ' Der Ordner des Verweisziels fehlt: dann scheitert gleich auch das Schreiben.
            End Try
            If ownPath IsNot Nothing Then
                paths.RemoveAll(Function(p) PathIdentity.AreSame(p, ownPath) OrElse
                                            PathIdentity.IsSameFileOnDisk(SidecarPathFor(p), SidecarPathFor(ownPath)))
            End If
            Return paths.Distinct(PathIdentity.Comparer).ToList()
        End Function

        ''' <summary>Der erste dieser Namen, neben dem eine Bearbeitung liegt, fuer die kein Name zum
        ''' Beiseitelegen mehr frei ist; sonst Nothing. Zu fragen, bevor geschrieben wird.</summary>
        Friend Shared Function FirstWithoutFreeAsideName(paths As IEnumerable(Of String)) As String
            Return paths.FirstOrDefault(Function(p) HasRecipeToSetAside(p) AndAlso Not CanSetAsideRecipe(p))
        End Function

        ''' <summary>Das Rezept einer Datei, deren Bildpunkte gleich MIT ihm neu geschrieben werden. Es geht
        ''' zusammen mit dem Ersetzen des Bildes weg (<see cref="ReplaceImageSettingRecipeAside"/>), nach
        ''' denselben Regeln wie bei <see cref="TryRemoveRecipe"/>: beiseite kommt, was nicht in den
        ''' Bildpunkten steckt.</summary>
        Friend NotInheritable Class BakedRecipe
            Friend ReadOnly ImagePath As String
            ''' <summary>Der Stand, aus dem das eingerechnete Rezept kam.</summary>
            Friend ReadOnly BakedFrom As SidecarStamp
            Private ReadOnly _keepAside As Func(Of Boolean)
            ''' <summary>Der Name, unter dem das Rezept nach dem Ersetzen liegt; Nothing, wenn es fort
            ''' ist oder keines da war.</summary>
            Friend Property SetAsidePath As String
            ''' <summary>Es wirkt nicht mehr, liess sich unter <see cref="SetAsidePath"/> aber nicht
            ''' loeschen.</summary>
            Friend Property IsLeftover As Boolean

            ''' <param name="keepAside">Gehoert es in jedem Fall beiseite statt fort? Gefragt erst beim
            ''' Ersetzen, auf dem Faden, der schreibt.</param>
            Friend Sub New(imagePath As String, bakedFrom As SidecarStamp, Optional keepAside As Func(Of Boolean) = Nothing)
                Me.ImagePath = imagePath
                Me.BakedFrom = bakedFrom
                _keepAside = keepAside
            End Sub

            Friend ReadOnly Property KeepsAside As Boolean
                Get
                    Return _keepAside IsNot Nothing AndAlso _keepAside()
                End Get
            End Property
        End Class

        ''' <summary>Der Abschluss nach dem Ersetzen: raeumt, was waehrenddessen ein anderer Rechner noch
        ''' hinlegte, und sagt, was aus dem Rezept wurde. Ergebnis und <paramref name="setAsidePath"/>
        ''' wie bei <see cref="TryRemoveRecipe"/>.</summary>
        Friend Shared Function TryFinishRemovingBaked(baked As BakedRecipe, ByRef setAsidePath As String) As Boolean
            setAsidePath = baked.SetAsidePath
            If Not MayHaveRecipeBeside(baked.ImagePath) Then Return Not baked.IsLeftover
            Dim lateAsidePath As String = Nothing
            Dim lateRemoved = TryRemoveRecipe(baked.ImagePath, baked.KeepsAside, lateAsidePath, baked.BakedFrom)
            If lateAsidePath IsNot Nothing OrElse Not lateRemoved Then setAsidePath = lateAsidePath
            Return lateRemoved AndAlso Not baked.IsLeftover
        End Function

        ''' <summary>Ersetzt ein Bild und raeumt die Bearbeitung des alten beiseite, als ein
        ''' Vorgang: erst kommt die Bearbeitung beiseite, dann laeuft <paramref name="replaceImage"/> (das
        ''' Umhaengen der fertigen Nachbardatei). Ist die Begleitdatei gesperrt oder laesst sie sich nicht
        ''' umbenennen, fliegt eine <see cref="ReplacedRecipeException"/>, und das Bild bleibt, wie es ist;
        ''' scheitert das Umhaengen, kommt die Bearbeitung zurueck. Die Sperren gelten bis zum Schluss,
        ''' dazwischen legt also kein anderer Schreiber dieser Anwendung ein neues Rezept hin. Endet das
        ''' Programm genau zwischen beidem, steht das alte Bild da, und seine Bearbeitung liegt unter einem
        ''' der Namen aus <see cref="OtherVersionPaths"/>.
        '''
        ''' <paramref name="imagePaths"/>: siehe <see cref="ReplacedRecipePaths"/>. Deren Rezepte gehoeren
        ''' zum alten Bild und bleiben beiseite. <paramref name="baked"/> steckt in den neuen
        ''' Bildpunkten und wird nach dem Ersetzen geloescht. Liegt daneben keines, wird dafuer auch
        ''' nichts gesperrt.
        '''
        ''' Wer schon die Sperre der Bilddatei haelt (OwnFileWrites.RewriteLockFor), darf rufen, umgekehrt
        ''' nie.</summary>
        Friend Shared Sub ReplaceImageSettingRecipeAside(imagePaths As IEnumerable(Of String), replaceImage As Action,
                                                         Optional baked As BakedRecipe = Nothing)
            Dim bakedPath = If(baked IsNot Nothing AndAlso Not IsReadOnlyFormat(baked.ImagePath) AndAlso
                               MayHaveRecipeBeside(baked.ImagePath), baked.ImagePath, Nothing)
            Dim paths = imagePaths.Where(Function(p) IsRecipeFormat(p)).
                                   Concat(If(bakedPath Is Nothing, Array.Empty(Of String)(), {bakedPath})).
                                   Distinct(PathIdentity.Comparer).
                                   OrderBy(Function(p) p, StringComparer.Ordinal).ToList()
            Dim bakedAsidePath As String = Nothing
            Dim bakedStaysAside = False
            Dim locks As New List(Of IDisposable)()
            Dim setAside As New List(Of (Sidecar As String, AsidePath As String))()
            SyncLock _writeLock
                Try
                    For Each imagePath In paths
                        Dim held = LockAcrossProcesses(imagePath)
                        If held Is Nothing Then Throw New ReplacedRecipeException(SidecarPathFor(imagePath))
                        locks.Add(held)
                    Next
                    For Each imagePath In paths
                        Dim isBaked = bakedPath IsNot Nothing AndAlso PathIdentity.AreSame(imagePath, bakedPath)
                        If Not If(isBaked, MayHaveRecipeBeside(imagePath), HasRecipeToSetAside(imagePath)) Then Continue For
                        Dim sidecar = SidecarPathFor(imagePath)
                        If isBaked Then
                            bakedStaysAside = baked.KeepsAside OrElse HasUnreadableRecipe(VariantKey.FileOf(imagePath)) OrElse
                                              RecipeChangedSince(imagePath, baked.BakedFrom)
                        End If
                        Dim mayGo = isBaked AndAlso Not bakedStaysAside
                        Dim asidePath = SetAsideSidecar(imagePath, mayUseReserve:=mayGo)
                        Dim onLastName = asidePath Is Nothing AndAlso mayGo
                        If onLastName Then asidePath = SetAsideOnLastName(imagePath)
                        If asidePath Is Nothing Then Throw New ReplacedRecipeException(sidecar)
                        setAside.Add((sidecar, asidePath))
                        ForgetDisplayFacts(sidecar)
                        If Not isBaked Then Continue For
                        bakedAsidePath = asidePath
                        ' Erst umbenannt, dann verglichen, siehe TryRemoveRecipe.
                        If mayGo AndAlso IsForeignRecipe(CaptureStampOf(asidePath, imagePath), baked.BakedFrom) Then
                            If onLastName Then Throw New ReplacedRecipeException(sidecar)
                            bakedStaysAside = True
                        End If
                    Next
                    replaceImage()
                Catch
                    For Each moved In setAside
                        Try
                            File.Move(moved.AsidePath, moved.Sidecar, overwrite:=False)
                        Catch ex As Exception
                            ' Sie liegt dann beiseite und geht mit dem Bild mit, verloren ist nichts.
                            DiagnosticLogService.LogException("Sidecar.PutBack", ex)
                        End Try
                        ForgetDisplayFacts(moved.Sidecar)
                    Next
                    Throw
                Finally
                    For i = locks.Count - 1 To 0 Step -1
                        locks(i).Dispose()
                    Next
                End Try
            End SyncLock
            ' Ab hier steht das neue Bild, und unter dem alten Namen wirkt nichts mehr.
            If bakedAsidePath Is Nothing Then Return
            If Not bakedStaysAside Then
                Try
                    File.Delete(bakedAsidePath)
                    Return
                Catch ex As Exception
                    DiagnosticLogService.LogException("Sidecar.DeleteBaked", ex)
                    baked.IsLeftover = True
                End Try
            End If
            baked.SetAsidePath = bakedAsidePath
        End Sub

        ''' <summary>Gehoert dieses gerade umbenannte Rezept einem anderen, oder laesst es sich nicht
        ''' lesen? Dann steckt es nicht in den Bildpunkten.</summary>
        Private Shared Function IsForeignRecipe(found As SidecarStamp, bakedFrom As SidecarStamp) As Boolean
            Return found.Exists AndAlso (String.Equals(found.RecipeKey, UnknownRecipe, StringComparison.Ordinal) OrElse
                                         RecipeDiffers(found, bakedFrom))
        End Function

        ''' <summary>Der Ausweg fuer ein eingerechnetes Rezept, wenn nachweislich alle Namen aus
        ''' <see cref="OtherVersionPaths"/> belegt sind: ein weiterer Name, nur fuer den Augenblick des
        ''' Ersetzens. Nothing, wenn doch einer frei ist oder das Umbenennen scheitert.</summary>
        Private Shared Function SetAsideOnLastName(path As String) As String
            If Not OtherVersionPaths(path).All(Function(candidate) ProbeSidecar(candidate) = SidecarReadResult.Read) Then Return Nothing
            Dim sidecar = SidecarPathFor(path)
            Dim lastName = $"{sidecar}.other{MaxOtherVersions + 2}"
            Try
                File.Move(sidecar, lastName, overwrite:=False)
                Return lastName
            Catch ex As Exception
                DiagnosticLogService.LogException("Sidecar.SetAside", ex)
                Return Nothing
            End Try
        End Function

        ''' <summary>Benennt die Begleitdatei auf den ersten freien Namen aus
        ''' <see cref="OtherVersionPaths"/> um. Umbenennen statt abschreiben: das geht auch, wenn sie sich
        ''' nicht lesen laesst. Eine vorhandene Datei wird nie ersetzt. Nothing, wenn kein Name frei ist
        ''' oder das Umbenennen scheitert. <paramref name="mayUseReserve"/>: auch der letzte Name, der
        ''' dem Raeumen des eigenen Rezepts vorbehalten ist.</summary>
        Private Shared Function SetAsideSidecar(path As String, Optional mayUseReserve As Boolean = False) As String
            Dim sidecar = SidecarPathFor(path)
            For Each candidate In OtherVersionPaths(path).Take(If(mayUseReserve, MaxOtherVersions + 1, MaxOtherVersions))
                If ProbeSidecar(candidate) <> SidecarReadResult.Missing Then Continue For
                Try
                    File.Move(sidecar, candidate, overwrite:=False)
                    DiagnosticLogService.LogAlways("Sidecar.SetAside", $"beiseitegelegt: {System.IO.Path.GetFileName(candidate)}")
                    Return candidate
                Catch ex As Exception
                    DiagnosticLogService.LogException("Sidecar.SetAside", ex)
                    ' Entstand der Name eben von aussen, wird der naechste versucht.
                    If ProbeSidecar(candidate) = SidecarReadResult.Missing Then Return Nothing
                End Try
            Next
            Return Nothing
        End Function

        ''' <summary>Ist noch ein Name frei, unter dem <see cref="TryRemoveRecipe"/> eine unlesbare
        ''' Begleitdatei beiseitelegen kann? Zu fragen, BEVOR die Bildpunkte geschrieben werden.</summary>
        Public Shared Function CanSetAsideRecipe(path As String) As Boolean
            Return OtherVersionPaths(path).Take(MaxOtherVersions).Any(Function(candidate) ProbeSidecar(candidate) = SidecarReadResult.Missing)
        End Function

        Public Const Extension As String = ".fpxmp"
        Private Const FormatVersion As Integer = 2
        ''' <summary>Die Nummer einer Datei, die mehr als eine Variante traegt (siehe
        ''' RawSidecarServiceVariants.vb). Eine Datei mit nur einer bleibt bei
        ''' <see cref="FormatVersion"/> und damit fuer aeltere Fassungen lesbar; eine mit mehreren
        ''' gilt dort als unlesbar und wird deshalb nicht angefasst. Sonst schriebe eine aeltere
        ''' Fassung sie beim naechsten Stern ohne die geparkten Varianten zurueck.</summary>
        Private Const VariantsFormatVersion As Integer = 3
        ''' <summary>DIE SCHWELLE GEGEN AELTERE FASSUNGEN. Eine Datei traegt diese Nummer, sobald sie
        ''' etwas enthaelt, das eine Fassung vor 0.9.92 beim Schreiben still verloere: ein Rezeptfeld,
        ''' das diese Fassung nicht kennt (aus einer neueren), ein Feld aus
        ''' <see cref="RecipeFieldsSinceFloor"/> mit gesetztem Wert, oder ein Element oder Attribut
        ''' der Wurzel, das hier niemand schreibt. Diese Fassungen lesen hoechstens
        ''' <see cref="VariantsFormatVersion"/>; eine hoehere Nummer ist fuer sie unlesbar, und
        ''' unlesbare Dateien fasst kein Schreiber an. Der Preis ist bewusst: eine alte Fassung zeigt
        ''' das Bild dann unbearbeitet, statt die Bearbeitung beim naechsten Stern zu zerstoeren.
        '''
        ''' Ab dieser Fassung bleibt Unbekanntes beim Schreiben erhalten (Rezeptfelder ueber
        ''' <see cref="ImageAdjustments.UnknownFields"/>, Teile der Wurzel ueber
        ''' <see cref="ForeignRootParts"/>); die Schwelle schuetzt also nur noch gegen die Fassungen
        ''' davor. Eine Datei ohne solche Teile bleibt bei 2 oder 3 und fuer jede Fassung lesbar.</summary>
        Private Const FloorFormatVersion As Integer = 4

        ''' <summary>Rezeptfelder, die NACH der Schwelle dazugekommen sind. Ein Feld gehoert hierher,
        ''' wenn eine Fassung vor 0.9.92 es nicht kennt; steht es mit einem anderen Wert als dem
        ''' eines neuen Rezepts in der Datei, bekommt sie <see cref="FloorFormatVersion"/>. Die
        ''' Pruefung "Rezeptfelder nach der Schwelle" haelt die Liste gegen den Grundstand aller
        ''' Felder von 0.9.91 (FerrumBuild/FerrumPix/Diagnostics/rezeptfelder-grundstand.txt): ein neues
        ''' Feld, das hier fehlt, meldet sie rot.
        '''
        ''' HazeModel: kam nach dem Release 0.9.91-1. Ohne Schwelle liesse 0.9.91 ein Rezept mit
        ''' neuem Dunst beschreibbar, verloere das Feld beim naechsten Stern, und der Dunst kaeme
        ''' danach in der alten Rechnung.
        '''
        ''' GrainModel: aus demselben Grund. Ohne Schwelle verloere eine aeltere Fassung das Feld,
        ''' und neues Korn kaeme danach in der alten Rechnung, mit anderer Bedeutung von Groesse und
        ''' Rauheit.
        '''
        ''' ToneRuleVersion: ebenso. Eine aeltere Fassung verloere das Feld beim naechsten Stern, und
        ''' abgesenkte Lichter nach positiver Belichtung rechneten danach wieder mit dem ganzen Wert
        ''' in der Kette. Gespeichert wird es nur, wo es wirkt (Belichtung ueber 0, Lichter unter 0);
        ''' jede andere Bearbeitung bleibt fuer aeltere Fassungen lesbar.
        '''
        ''' ChdkDevelopmentVersion: ebenso. Eine aeltere Fassung verloere das Feld beim naechsten
        ''' Stern, und die Bearbeitung einer CHDK-DNG entwickelte danach auf dem alten Weg, mit einer
        ''' Belichtung, die fuer den neuen eingestellt war. Es steht nur bei CHDK-DNGs im Rezept
        ''' (ImageAdjustments.ChdkDevelopmentVersionForNewRecipe).
        '''
        ''' LensTcaAuto: ebenso. Eine aeltere Fassung verloere den Vermerk beim naechsten Stern, und
        ''' die Werte, die die Automatik der Farbsaeume gesetzt hat, gaelten danach als Werte von
        ''' Hand, also als Bearbeitung. Gesetzt ist es nur, wo die Automatik gelaufen ist oder der
        ''' Nutzer die Regler bewegt hat.
        '''
        ''' SharpenNoiseThreshold: ebenso. Eine aeltere Fassung verloere das Feld beim naechsten
        ''' Stern, und die Schaerfe rechnete danach ohne Rauschschwelle, also anders als bearbeitet.
        ''' Es steht in jedem Rezept einer RAW, das von den Startwerten ab diesem Stand ausging; solche
        ''' Bearbeitungen sind fuer Fassungen vor 0.9.92 damit unlesbar und erscheinen dort
        ''' unbearbeitet.
        '''
        ''' SharpenDeconvolutionModel: ebenso. Eine aeltere Fassung verloere das Feld beim naechsten
        ''' Stern, und ein neu gewaehltes Zurueckrechnen schaerfte danach ohne Rauschschwelle. Es steht
        ''' nur in Rezepten, die das Zurueckrechnen ab diesem Stand neu gewaehlt haben.
        '''
        ''' ColorNoiseModel: ebenso. Eine aeltere Fassung verloere das Feld beim naechsten Stern, und
        ''' die Farbrauschminderung verschoebe danach wieder die Helligkeit. Es steht in jedem Rezept
        ''' mit Farbrauschminderung, die ab diesem Stand neu entstanden ist, also auch in jedem Rezept
        ''' einer RAW, das von den Startwerten ausging.
        '''
        ''' ContrastPivotVersion: ebenso. Eine aeltere Fassung verloere das Feld beim naechsten Stern,
        ''' und der Kontrast drehte danach wieder fest statt um den Punkt des Bildes. Gespeichert wird
        ''' es nur mit Kontrast; jede andere Bearbeitung bleibt fuer aeltere Fassungen lesbar.
        '''
        ''' HighlightsShapeVersion: ebenso. Eine aeltere Fassung verloere das Feld beim naechsten
        ''' Stern, und die Lichter waehlten ihre Kurve danach wieder mit den harten Stufen. Gespeichert
        ''' wird es nur mit Lichtern; jede andere Bearbeitung bleibt fuer aeltere Fassungen lesbar.
        '''
        ''' HighlightsChromaVersion: ebenso. Eine aeltere Fassung verloere das Feld beim naechsten
        ''' Stern, und warme helle Toene saehen nach dem Absenken der Lichter wieder bunter aus.
        ''' Gespeichert wird es nur mit Lichtern unter 0.
        '''
        ''' ShadowsGainVersion: ebenso. Eine aeltere Fassung verloere das Feld beim naechsten Stern,
        ''' und gehobene Tiefen verschoeben grosse dunkle Flaechen danach wieder grau. Gespeichert wird
        ''' es nur mit gehobenen Tiefen.
        '''
        ''' WhitesShapeVersion: ebenso. Eine aeltere Fassung verloere das Feld beim naechsten Stern,
        ''' und Weiss rechnete danach wieder mit der linearen Teilung im Wert. Gespeichert wird es nur
        ''' mit Weiss.
        '''
        ''' BlacksShapeVersion: ebenso. Eine aeltere Fassung verloere das Feld beim naechsten Stern,
        ''' und Schwarz nach unten saettigte danach wieder an der Mindeststeigung der Tontabelle.
        ''' Gespeichert wird es nur mit Schwarz unter 0.
        '''
        ''' ExposureShapeVersion: ebenso. Eine aeltere Fassung verloere das Feld beim naechsten Stern,
        ''' und die Belichtung eines fertigen Bildes rechnete danach wieder mit der alten Schulter.
        ''' Gespeichert wird es nur mit Belichtung ungleich 0.
        '''
        ''' HighlightColorVersion: ebenso. Eine aeltere Fassung verloere das Feld beim naechsten
        ''' Stern, und die RAW entwickelte danach ohne Kanalzug und gemeinsame Schulter. Es steht mit 1
        ''' in jedem Rezept einer RAW, das von den Startwerten ab diesem Stand ausging; solche
        ''' Bearbeitungen sind fuer aeltere Fassungen damit unlesbar und erscheinen dort unbearbeitet.
        '''
        ''' ToneRestoreVersion: ebenso. Eine aeltere Fassung verloere das Feld beim naechsten Stern,
        ''' und der Restore der Tonstufe hoebe danach wieder die Farbe des Rauschens mit. Gespeichert
        ''' wird es nur mit einem Tonregler oder einer Kurve.
        '''
        ''' SharpenNoiseThresholdModel: ebenso. Eine aeltere Fassung verloere das Feld beim naechsten
        ''' Stern, und die Rauschschwelle mass danach wieder am Eingang der Schaerfe statt vor der
        ''' Punktkette. Es steht mit der Schwelle in jedem Rezept einer RAW, das von den Startwerten ab
        ''' diesem Stand ausging.
        '''
        ''' MixerVersion: ebenso. Eine aeltere Fassung verloere das Feld beim naechsten Stern, und der
        ''' Farbmischer rechnete danach wieder mit dem Sprung an L 0,5 und den alten Staerken der
        ''' Luminanz. Gespeichert wird es nur mit einem Band des Farbmischers.
        '''
        ''' TransparentEdgeModel: ebenso. Eine aeltere Fassung verloere das Feld beim naechsten Stern, und
        ''' am Rand eines freigestellten Motivs stuende danach wieder ein Saum. Gespeichert wird es nur
        ''' mit Klarheit, Struktur, Schaerfe, Rauschminderung, Farbflecken, Dunst oder Staub.
        '''
        ''' Midtones und MidtonesVersion: ebenso. Eine aeltere Fassung verloere den Regler beim
        ''' naechsten Stern, und das Bild saehe danach ohne die Mitteltoene aus. Beides steht nur mit
        ''' Mitteltoenen ungleich 0 anders als in einem neuen Rezept.
        '''
        ''' CameraProfile, CameraProfileName, CameraProfileDigest, CameraProfileToneCurve,
        ''' CameraProfileXmpDigest: ebenso. Eine
        ''' aeltere Fassung verloere das Kameraprofil beim naechsten Stern, und das Bild entwickelte
        ''' danach im Standard. Sie stehen nur mit gewaehltem Profil anders als in einem neuen Rezept.
        '''
        ''' RawModelDenoiseMethod, RawModelDenoiseNetwork: ebenso. Eine aeltere Fassung verloere sie beim
        ''' naechsten Stern, und das Bild waere danach mit dem anderen Modell entrauscht. Sie stehen nur mit einem
        ''' Entrauschen auf dem Mosaik anders als in einem neuen Rezept.
        '''
        ''' ForeignMasksSkipped: nur ein Vermerk. Er entsteht bei der Uebernahme aus einer fremden
        ''' Entwicklung, und solche Rezepte tragen die Schwelle ohnehin (LensTcaAuto).
        '''
        ''' WhiteBalanceBakedGains: ebenso. Eine aeltere Fassung verloere das Feld beim naechsten
        ''' Stern, und ein eigener Weissabgleich an Sonys Groessen M und S kaeme danach ohne die
        ''' Helligkeit von Weissabgleich Modell 5. Es steht nur in Rezepten solcher Dateien.
        '''
        ''' HdrStillVersion: ebenso. Eine aeltere Fassung verloere das Feld beim naechsten Stern, und die
        ''' Bearbeitung eines HDR-Bildes saesse danach wieder auf dem ungewandelten Bild. Es steht nur an
        ''' Bearbeitungen solcher Dateien (ImageAdjustments.HdrStillVersionForFile).
        '''
        ''' ProfileTableOrderVersion: ebenso. Eine aeltere Fassung verloere das Feld beim naechsten Stern,
        ''' und die Farbtabellen des Kameraprofils wirkten danach wieder vor dem Weissabgleich. Gespeichert
        ''' wird es nur mit Kameraprofil und eigenem Weissabgleich.
        '''
        ''' SaturationVersion: ebenso. Eine aeltere Fassung verloere das Feld beim naechsten Stern, und
        ''' die Saettigung einer RAW rechnete danach wieder hinter der Tonkurve. Gespeichert wird es nur
        ''' mit Saettigung ungleich 0.
        '''
        ''' StructureVersion: ebenso. Eine aeltere Fassung verloere das Feld beim naechsten Stern, und die
        ''' Struktur wirkte danach mit dem kleinen Radius der Fassung 0. Gespeichert wird es nur mit
        ''' Struktur.</summary>
        Friend Shared ReadOnly RecipeFieldsSinceFloor As String() = {"HazeModel", "GrainModel", "ToneRuleVersion", "ChdkDevelopmentVersion", "LensTcaAuto", "SharpenNoiseThreshold", "SharpenDeconvolutionModel", "ColorNoiseModel", "ContrastPivotVersion", "HighlightsShapeVersion", "HighlightsChromaVersion", "ShadowsGainVersion", "WhitesShapeVersion", "BlacksShapeVersion", "ExposureShapeVersion", "HighlightColorVersion", "CameraVignettingVersion", "ToneRestoreVersion", "SharpenNoiseThresholdModel", "Midtones", "MidtonesVersion", "MixerVersion", "TransparentEdgeModel", "CameraProfile", "CameraProfileName", "CameraProfileDigest", "CameraProfileToneCurve", "CameraProfileXmpDigest", "ForeignMasksSkipped", "RawModelDenoiseMethod", "RawModelDenoiseNetwork", "WhiteBalanceBakedGains", "HdrStillVersion", "ProfileTableOrderVersion", "SaturationVersion", "StructureVersion"}
        Private Shared ReadOnly Ns As XNamespace = "https://github.com/Bitpainter75/FerrumPix/ns/recipe/1.0"
        Private Shared ReadOnly _writeLock As New Object()

        ''' <summary>Haelt dieser Faden die Schreibsperre der .fpxmp? (CatalogFileBatch)</summary>
        Friend Shared ReadOnly Property HoldsWriteLock As Boolean
            Get
                Return Threading.Monitor.IsEntered(_writeLock)
            End Get
        End Property

        ''' <summary>Katalogteil einer .fpxmp. Nullable Werte unterscheiden alte Version-1-Dateien
        ''' ohne Katalogblock und Angaben, die der Anwender nie angefasst hat, von einem bewusst
        ''' gesetzten 0/False; HasKeywords tut dasselbe fuer eine bewusst geleerte Stichwortliste.</summary>
        Public NotInheritable Class RawSidecarCatalogData
            Public Property Rating As Integer?
            Public Property IsFavorite As Boolean?
            ''' Nothing = Feld fehlt, Leerstring = Etikett bewusst entfernt.
            Public Property ColorLabel As String = Nothing
            Public Property Keywords As New List(Of String)()
            Public Property HasKeywords As Boolean
            ''' Nothing = Feld fehlt; sonst -1 verworfen, 0 keine, 1 behalten.
            Public Property PickState As Integer?
        End Class

        ''' <summary>"foto.cr2" -> "foto.cr2.fpxmp" (voller Name bleibt erhalten, damit
        ''' foto.cr2 und foto.dng nie um denselben Sidecar konkurrieren). Der Schluessel einer
        ''' Variante fuehrt zur Begleitdatei ihrer Datei: alle Varianten teilen sich die eine.</summary>
        Public Shared Function SidecarPathFor(rawPath As String) As String
            Return VariantKey.FileOf(rawPath) & Extension
        End Function

        Public Shared Function Exists(rawPath As String) As Boolean
            Return Not String.IsNullOrWhiteSpace(rawPath) AndAlso File.Exists(SidecarPathFor(rawPath))
        End Function

        ''' <summary>Schreibt das Rezept neben die RAW-Datei (atomar via Temp+Move). False bei Fehler -
        ''' der Aufrufer behaelt dann sein normales "ungespeicherte Aenderungen"-Verhalten.</summary>
        ''' <param name="developedThumbnail">Der Vermerk, dass die Kachel dieser Datei entwickelt
        ''' gezeigt wird, auch wenn die Einstellung dafuer aus ist (siehe
        ''' <see cref="ReadDevelopedThumbnail"/>). Nothing laesst einen vorhandenen Vermerk stehen:
        ''' der Editor und jeder andere Schreiber sollen ihn nicht still verlieren.</param>
        ''' <param name="requireAbsent">Nur anlegen, wenn am Ziel noch keine Datei liegt. Fuer Aufrufer,
        ''' die vorher "fehlt" gelesen haben: entsteht die Datei dazwischen, wird sie nicht ersetzt,
        ''' und das Ergebnis ist False.</param>
        ''' <param name="edited">Der Vermerk "bearbeitet" (siehe <see cref="IsEditedFile"/>). Gesetzt
        ''' wird er dort, wo bearbeitet wird; Nothing laesst einen vorhandenen stehen, wie beim
        ''' Vermerk der entwickelten Kachel.</param>
        Public Shared Function TryWrite(rawPath As String, adjustments As ImageAdjustments,
                                        Optional developedThumbnail As Boolean? = Nothing,
                                        Optional requireAbsent As Boolean = False,
                                        Optional edited As Boolean? = Nothing) As Boolean
            Return WriteChecked(rawPath, adjustments, Nothing, developedThumbnail, edited, requireAbsent).Succeeded
        End Function

        ' ── Stand beim Lesen, Vergleich vor dem Schreiben ─────────────────────────
        ' Wer eine Begleitdatei liest, lange damit arbeitet und dann schreibt (der Editor), merkt
        ' sich ihren Stand (SidecarStamp). Vor dem Schreiben wird er mit der Platte verglichen,
        ' immer ueber die Bytes, nie nur ueber Zeit und Laenge: grob aufloesende Dateisysteme (FAT,
        ' SMB) tragen nach zwei Schreibvorgaengen dieselbe Zeit, und eine geaenderte Bewertung
        ' aendert die Laenge nicht. Ist die Datei inzwischen anders, gibt es vier Ausgaenge
        ' (SidecarWriteOutcome); keiner verliert eine Bearbeitung still.
        '
        ' Zwischen Prozessen dieser Anwendung haelt eine benannte Sperre je Begleitdatei Lesen und
        ' Schreiben zusammen (LockAcrossProcesses). Gegen andere Programme und gegen einen zweiten
        ' Rechner auf derselben Freigabe hilft sie nicht: dort vergleicht der Schreiber unmittelbar
        ' vor dem Umbenennen noch einmal die Bytes mit dem Stand, auf dem seine Entscheidung beruht,
        ' und faengt bei einer Abweichung von vorn an (hoechstens MaxWriteAttempts mal). Das Fenster
        ' zwischen diesem Vergleich und dem Umbenennen schliesst das nicht ganz.

        ''' <summary>Der Stand einer Begleitdatei, wie ein Leser ihn gesehen hat: ob sie da war, ein
        ''' SHA-256 ihrer Bytes, das Rezept des gemeinten Schluessels in vergleichbarer Form und ihr
        ''' Katalogblock. Der Editor holt ihn beim Oeffnen (<see cref="ReadStamp"/>) und reicht ihn
        ''' beim Speichern an <see cref="TryWriteChecked"/>.</summary>
        Public NotInheritable Class SidecarStamp
            ''' Der Schluessel, fuer den der Stand gilt: die Datei oder eine ihrer Varianten.
            Public ReadOnly Property ItemPath As String
            Public ReadOnly Property Exists As Boolean
            ''' SHA-256 der Bytes; Nothing ohne Datei oder wenn sie sich nicht lesen liess.
            Public ReadOnly Property ContentHash As String
            ''' Das Rezept als JSON nach dem Lesen und erneuten Schreiben. Nothing heisst: kein Rezept
            ''' (keine Datei, oder nur Katalogdaten mit neutralem Rezept und ohne Vermerk
            ''' "bearbeitet"). <see cref="UnknownRecipe"/> heisst: nicht verstanden.
            Friend ReadOnly Property RecipeKey As String
            ''' Der Katalogblock des Schluessels; Nothing ohne Block.
            Friend ReadOnly Property Catalog As RawSidecarCatalogData
            ''' Die Bytes selbst, nur fuer das Aufheben unter dem Schreibvorgang; der Editor
            ''' bekommt einen Stand ohne sie.
            Friend ReadOnly Property Bytes As Byte()

            Friend Sub New(itemPath As String, exists As Boolean, contentHash As String, recipeKey As String,
                           catalog As RawSidecarCatalogData, bytes As Byte())
                Me.ItemPath = itemPath
                Me.Exists = exists
                Me.ContentHash = contentHash
                Me.RecipeKey = recipeKey
                Me.Catalog = catalog
                Me.Bytes = bytes
            End Sub

            ''' <summary>Derselbe Stand ohne die Bytes.</summary>
            Friend Function WithoutBytes() As SidecarStamp
                Return New SidecarStamp(ItemPath, Exists, ContentHash, RecipeKey, Catalog, Nothing)
            End Function

            ''' <summary>Liegt auf der Platte noch genau dieser Inhalt? Ein Stand mit unbekanntem
            ''' Inhalt gleicht nie.</summary>
            Friend Function SameContentAs(other As SidecarStamp) As Boolean
                If other Is Nothing OrElse Exists <> other.Exists Then Return False
                If Not Exists Then Return True
                Return ContentHash IsNot Nothing AndAlso String.Equals(ContentHash, other.ContentHash, StringComparison.Ordinal)
            End Function
        End Class

        ''' <summary>Steht fuer ein Rezept, das sich nicht lesen liess. Gleicht keinem anderen und
        ''' keinem JSON, ein Vergleich damit faellt also immer auf die sichere Seite.</summary>
        Friend Const UnknownRecipe As String = "?unbekannt"

        ''' <summary>Was <see cref="TryWriteChecked"/> getan hat.</summary>
        Public Enum SidecarWriteOutcome
            ''' Die Datei war, wie sie gelesen wurde; der neue Stand ist geschrieben.
            Written
            ''' Ein anderer hat nur Katalog, Beschreibung, Varianten oder Vermerke geaendert, oder
            ''' dasselbe Rezept geschrieben: unser Rezept mit seinen uebrigen Teilen ist geschrieben.
            Merged
            ''' Am Rezept war seit dem Lesen nichts geaendert, ein anderer hat es aber neu
            ''' geschrieben: seine Fassung bleibt, geschrieben wird nichts.
            Adopted
            ''' Beide haben das Rezept geaendert: die Fassung der Platte liegt daneben als
            ''' <see cref="SidecarWriteResult.PreservedPath"/>, unsere ist geschrieben.
            Preserved
            Failed
        End Enum

        Public NotInheritable Class SidecarWriteResult
            Public Property Outcome As SidecarWriteOutcome = SidecarWriteOutcome.Failed
            ''' Bei Preserved die aufgehobene fremde Fassung.
            Public Property PreservedPath As String
            ''' Der Stand fuer das naechste Speichern. Nach Adopted bleibt es der alte: der Leser
            ''' zeigt weiter seinen Stand, und speichert er spaeter eine Aenderung daran, muss die
            ''' fremde Fassung aufgehoben werden statt ersetzt.
            Public Property Stamp As SidecarStamp

            Public ReadOnly Property Succeeded As Boolean
                Get
                    Return Outcome <> SidecarWriteOutcome.Failed
                End Get
            End Property
        End Class

        ''' <summary>So oft wird neu entschieden, wenn ein anderes Programm zwischen Pruefung und
        ''' Umbenennen schreibt. Danach gilt das Schreiben als gescheitert.</summary>
        Private Const MaxWriteAttempts As Integer = 3

        ''' <summary>Hoechstens so viele aufgehobene fremde Fassungen je Begleitdatei
        ''' (".other", ".other2" bis ".other4"). Sind alle belegt und anders, wird nicht geschrieben.</summary>
        Public Const MaxOtherVersions As Integer = 4
        Public Const OtherVersionSuffix As String = ".other"

        ''' <summary>Der Stand der Begleitdatei zu diesem Schluessel (Datei oder Variante), fuer
        ''' <see cref="TryWriteChecked"/>. VOR dem Lesen des Rezepts holen: aendert ein anderer die
        ''' Datei dazwischen, ist der Stand der aeltere, und das Speichern hebt die fremde Fassung
        ''' im Zweifel auf, statt sie zu ersetzen.</summary>
        Public Shared Function ReadStamp(rawPath As String) As SidecarStamp
            If String.IsNullOrWhiteSpace(rawPath) Then Return Nothing
            CatalogFileBatch.Settle(rawPath)
            SyncLock _writeLock
                Return CaptureStamp(rawPath).WithoutBytes()
            End SyncLock
        End Function

        ''' <summary>Ein Stand, der nichts weiss: fuer einen Leser, der den Stand nicht holen konnte.
        ''' Jede vorhandene Datei gilt dann als fremd geaendert, und ihr Rezept wird aufgehoben, bevor
        ''' ein anderes sie ersetzt.</summary>
        Public Shared Function UnknownStamp(rawPath As String) As SidecarStamp
            Return New SidecarStamp(rawPath, True, Nothing, UnknownRecipe, Nothing, Nothing)
        End Function

        ''' <summary>Die Pfade der aufgehobenen fremden Fassungen dieser Datei, ob vorhanden oder
        ''' nicht: "foto.cr2.fpxmp.other", dann ".other2" bis ".other4". Dahinter der Ersatzname
        ''' ".other5": ueber ihn raeumt <see cref="TryRemoveRecipe"/>, wenn die vier belegt sind.</summary>
        Public Shared Function OtherVersionPaths(rawPath As String) As List(Of String)
            Dim sidecar = SidecarPathFor(rawPath)
            Dim result As New List(Of String)()
            For index = 1 To MaxOtherVersions + 1
                result.Add(sidecar & OtherVersionSuffix & If(index = 1, "", index.ToString(Globalization.CultureInfo.InvariantCulture)))
            Next
            Return result
        End Function

        ''' <summary>Schreibt das Rezept wie <see cref="TryWrite"/>, vergleicht aber vorher die
        ''' Datei mit dem Stand <paramref name="opened"/> beim Lesen. Ohne Stand (Nothing) wie
        ''' TryWrite. Siehe <see cref="SidecarWriteOutcome"/> fuer die Ausgaenge.</summary>
        Public Shared Function TryWriteChecked(rawPath As String, adjustments As ImageAdjustments,
                                               opened As SidecarStamp,
                                               Optional developedThumbnail As Boolean? = Nothing,
                                               Optional edited As Boolean? = Nothing) As SidecarWriteResult
            If opened IsNot Nothing AndAlso Not String.Equals(opened.ItemPath, rawPath, PathIdentity.Comparison) Then
                ' Der Stand eines anderen Schluessels taugt nicht als Vergleich. Unbekannt ist
                ' sicherer als keiner: dann wird eine abweichende Datei aufgehoben statt ersetzt.
                DiagnosticLogService.LogAlways("Sidecar.Write", $"Stand gehoert zu einem anderen Schluessel: {Path.GetFileName(opened.ItemPath)}")
                opened = New SidecarStamp(rawPath, True, Nothing, UnknownRecipe, Nothing, Nothing)
            End If
            Return WriteChecked(rawPath, adjustments, opened, developedThumbnail, edited, requireAbsent:=False)
        End Function

        Private Shared Function WriteChecked(rawPath As String, adjustments As ImageAdjustments, opened As SidecarStamp,
                                             developedThumbnail As Boolean?, edited As Boolean?,
                                             requireAbsent As Boolean) As SidecarWriteResult
            Dim failed = New SidecarWriteResult With {.Outcome = SidecarWriteOutcome.Failed, .Stamp = opened}
            If String.IsNullOrWhiteSpace(rawPath) OrElse adjustments Is Nothing Then Return failed
            Dim held = CatalogFileBatch.Reserve(rawPath)
            Try
                SyncLock _writeLock
                    Using crossLock = LockAcrossProcesses(rawPath)
                        If crossLock Is Nothing Then Return failed
                        For attempt = 1 To MaxWriteAttempts
                            Dim disk As SidecarStamp = Nothing
                            Dim result = WriteCheckedOnce(rawPath, adjustments, opened, developedThumbnail, edited,
                                                          requireAbsent, disk)
                            If result IsNot Nothing Then Return result
                            ' Nothing: gescheitert. Hat sich die Datei seit der Entscheidung geaendert,
                            ' wird neu entschieden, sonst bleibt es dabei.
                            If disk Is Nothing OrElse CaptureStamp(rawPath, parse:=False).SameContentAs(disk) Then Return failed
                            DiagnosticLogService.LogAlways("Sidecar.Write",
                                $"waehrend des Schreibens von aussen geaendert, Versuch {attempt}: {Path.GetFileName(SidecarPathFor(rawPath))}")
                        Next
                        Return failed
                    End Using
                End SyncLock
            Catch ex As Exception
                DiagnosticLogService.LogException("Sidecar.Write", ex)
                Return failed
            Finally
                held.Dispose()
            End Try
        End Function

        ''' <summary>Ein Durchgang von <see cref="WriteChecked"/>: Platte lesen, entscheiden,
        ''' schreiben. Nothing heisst gescheitert; <paramref name="disk"/> ist dann der Stand, auf dem
        ''' die Entscheidung beruhte, oder Nothing, wenn es gar nicht so weit kam.</summary>
        Private Shared Function WriteCheckedOnce(rawPath As String, adjustments As ImageAdjustments, opened As SidecarStamp,
                                                 developedThumbnail As Boolean?, edited As Boolean?,
                                                 requireAbsent As Boolean, ByRef disk As SidecarStamp) As SidecarWriteResult
            Dim variantId As String = Nothing
            Dim file = VariantKey.Split(rawPath, variantId)
            Dim captured = CaptureStamp(rawPath)
            Dim existing As ImageAdjustments = Nothing
            Dim state = ReadStoredRecipe(rawPath, existing)
            If state = SidecarReadResult.Unreadable Then Return Nothing
            If requireAbsent AndAlso captured.Exists Then Return Nothing
            disk = captured

            Dim outcome = SidecarWriteOutcome.Written
            Dim preserved As String = Nothing
            Dim diskChanged = opened IsNot Nothing AndAlso Not opened.SameContentAs(captured)
            If diskChanged Then
                Dim ours = NormalizedRecipe(adjustments)
                If String.Equals(captured.RecipeKey, opened.RecipeKey, StringComparison.Ordinal) OrElse
                   String.Equals(captured.RecipeKey, ours, StringComparison.Ordinal) Then
                    ' Das Rezept der Platte ist das gelesene oder schon unseres: der andere hat nur
                    ' den Rest geaendert, und der bleibt beim Schreiben stehen.
                    outcome = SidecarWriteOutcome.Merged
                ElseIf String.Equals(ours, opened.RecipeKey, StringComparison.Ordinal) Then
                    ' Wir haben am Rezept nichts geaendert, der andere schon: seine Fassung gilt.
                    DiagnosticLogService.LogAlways("Sidecar.Write", $"fremde Fassung uebernommen: {Path.GetFileName(SidecarPathFor(file))}")
                    SyncCatalogFromFile(file)
                    Return New SidecarWriteResult With {.Outcome = SidecarWriteOutcome.Adopted, .Stamp = opened}
                ElseIf captured.Exists Then
                    ' Beide haben das Rezept geaendert: die Fassung der Platte geht nicht verloren.
                    preserved = PreserveOtherVersion(SidecarPathFor(file), captured.Bytes)
                    If preserved Is Nothing Then
                        DiagnosticLogService.LogAlways("Sidecar.Write",
                            $"fremde Fassung nicht aufzuheben, nichts geschrieben: {Path.GetFileName(SidecarPathFor(file))}")
                        Return Nothing
                    End If
                    outcome = SidecarWriteOutcome.Preserved
                End If
            End If

            Dim written As Boolean
            If variantId.Length > 0 Then
                written = WriteVariantRecipe(file, variantId, adjustments, edited, guard:=captured) = ModifyRecipeResult.Written
            Else
                Dim catalog = LibraryService.Instance.GetSidecarCatalogDataForWrite(rawPath)
                ' Was ein anderer seit dem Lesen am Katalog geaendert hat, gilt Feld fuer Feld vor
                ' dem Stand der eigenen Datenbank, der davon nichts weiss.
                If diskChanged Then catalog = MergeCatalog(opened.Catalog, captured.Catalog, catalog)
                written = TryWriteCore(rawPath, adjustments, catalog, developedThumbnail, edited,
                                       requireAbsent:=Not captured.Exists, guard:=captured)
            End If
            If Not written Then Return Nothing
            If diskChanged Then
                DiagnosticLogService.LogAlways("Sidecar.Write",
                    $"fremde Aenderung gefunden, Ausgang {outcome}: {Path.GetFileName(SidecarPathFor(file))}")
                If variantId.Length = 0 Then SyncCatalogFromFile(file)
            End If
            Return New SidecarWriteResult With {
                .Outcome = outcome,
                .PreservedPath = preserved,
                .Stamp = If(opened Is Nothing, Nothing, CaptureStamp(rawPath).WithoutBytes())}
        End Function

        ''' <summary>Liest die Begleitdatei EINMAL als Bytes und leitet alles aus diesen ab.
        ''' Fehlt sie, ein Stand ohne Datei; laesst sie sich nicht lesen, einer mit unbekanntem
        ''' Inhalt. Ohne <paramref name="parse"/> nur Dasein und Hash, fuer den Vergleich vor dem
        ''' Umbenennen.</summary>
        Private Shared Function CaptureStamp(rawPath As String, Optional parse As Boolean = True) As SidecarStamp
            Return CaptureStampOf(SidecarPathFor(rawPath), rawPath, parse)
        End Function

        ''' <summary>Wie <see cref="CaptureStamp"/>, aus einer Begleitdatei unter anderem Namen.</summary>
        Private Shared Function CaptureStampOf(sidecar As String, rawPath As String, Optional parse As Boolean = True) As SidecarStamp
            Select Case ProbeSidecar(sidecar)
                Case SidecarReadResult.Missing
                    Return New SidecarStamp(rawPath, False, Nothing, Nothing, Nothing, Nothing)
                Case SidecarReadResult.Unreadable
                    Return New SidecarStamp(rawPath, True, Nothing, UnknownRecipe, Nothing, Nothing)
            End Select
            Dim bytes As Byte()
            Try
                bytes = File.ReadAllBytes(sidecar)
            Catch ex As FileNotFoundException
                Return New SidecarStamp(rawPath, False, Nothing, Nothing, Nothing, Nothing)
            Catch ex As DirectoryNotFoundException
                Return New SidecarStamp(rawPath, False, Nothing, Nothing, Nothing, Nothing)
            Catch
                Return New SidecarStamp(rawPath, True, Nothing, UnknownRecipe, Nothing, Nothing)
            End Try
            Dim hash = Convert.ToHexString(SHA256.HashData(bytes))
            If Not parse Then Return New SidecarStamp(rawPath, True, hash, UnknownRecipe, Nothing, bytes)
            Dim recipeKey = UnknownRecipe
            Dim catalog As RawSidecarCatalogData = Nothing
            Try
                Using stream As New MemoryStream(bytes, writable:=False)
                    Dim root = XDocument.Load(stream).Root
                    recipeKey = RecipeKeyFromRoot(root, rawPath)
                    catalog = CatalogFromRoot(root, rawPath)
                End Using
            Catch
                recipeKey = UnknownRecipe
            End Try
            Return New SidecarStamp(rawPath, True, hash, recipeKey, catalog, bytes)
        End Function

        ''' <summary>Das Rezept des Schluessels in vergleichbarer Form (siehe
        ''' <see cref="SidecarStamp.RecipeKey"/>). Dieselben Regeln wie <see cref="ReadRecipeCore"/>:
        ''' was dort unlesbar ist, ist hier <see cref="UnknownRecipe"/>.</summary>
        Private Shared Function RecipeKeyFromRoot(root As XElement, rawPath As String) As String
            If root Is Nothing OrElse root.Name <> Ns + "recipe" Then Return UnknownRecipe
            Dim version As Integer
            If Not Integer.TryParse(root.Attribute("version")?.Value, Globalization.NumberStyles.Integer,
                                    Globalization.CultureInfo.InvariantCulture, version) Then Return UnknownRecipe
            If version < 1 OrElse version > FloorFormatVersion Then Return UnknownRecipe
            Dim variants As VariantSet = Nothing
            If Not TryParseVariants(root, variants) Then Return UnknownRecipe
            Dim variantId As String = Nothing
            Dim file = VariantKey.Split(rawPath, variantId)
            Dim json As String
            If variantId.Length > 0 Then
                Dim entry = variants?.Find(variantId)
                If entry Is Nothing Then Return UnknownRecipe
                json = entry.Json
            Else
                Dim node = root.Element(Ns + "adjustments")
                If node Is Nothing Then Return UnknownRecipe
                json = node.Value
            End If
            Dim adjustments = FpxService.DeserializeAdjustments(json)
            If adjustments Is Nothing Then Return UnknownRecipe
            DenoiseModelService.MigrateLegacyRecipe(adjustments, file)
            Dim key = NormalizedRecipe(adjustments)
            Dim editedMark As Boolean? = Nothing
            If variantId.Length > 0 Then
                editedMark = variants.Find(variantId).Edited
            Else
                Dim editedValue = root.Attribute(EditedAttribute)?.Value
                If editedValue IsNot Nothing Then editedMark = String.Equals(editedValue, "true", StringComparison.OrdinalIgnoreCase)
            End If
            ' Eine Datei, die nur Katalogdaten traegt (angelegt von einem Stern oder Stichwort), hat kein
            ' Rezept (CarriesNoRecipe). Sonst hielte das Speichern im Editor einen Stern, der
            ' waehrenddessen vergeben wurde, fuer ein fremdes Rezept und hoebe die Datei auf.
            If CarriesNoRecipe(adjustments, editedMark) Then Return Nothing
            ' Dieselbe Fassung der CHDK-Entwicklung wie jeder Leser (ApplyChdkVersionOnRead): ein
            ' Editor, der das Rezept so gelesen und nicht veraendert hat, vergleicht sonst seine
            ' Fassung mit der gespeicherten und hielte sie fuer eine eigene Aenderung.
            Dim storedAspectCrop = adjustments.RawCameraAspectCrop
            ApplyChdkVersionOnRead(rawPath, adjustments, editedMark)
            MarkHdrStillOnRead(rawPath, adjustments, editedMark)
            If adjustments.ChdkDevelopmentVersion <> 0 OrElse adjustments.HdrStillVersion <> 0 OrElse adjustments.HighlightColorVersion <> 0 OrElse
               adjustments.CameraVignettingVersion <> 0 OrElse adjustments.RawCameraAspectCrop <> storedAspectCrop Then key = NormalizedRecipe(adjustments)
            Return key
        End Function

        ''' <summary>Ein Rezept so, wie es in die Datei ginge: gebackene Vorgaenge noch anzuwenden
        ''' (siehe TryWriteCore), als JSON. Ohne den Namen aus der Weissabgleich-Liste: er folgt den
        ''' Werten, und der Editor berichtigt ihn schon beim Oeffnen. Das ist keine Aenderung.</summary>
        Private Shared Function NormalizedRecipe(adjustments As ImageAdjustments) As String
            If adjustments Is Nothing Then Return Nothing
            Dim copy = adjustments.Clone()
            copy.MarkBakedOperationsOpen()
            copy.WhiteBalanceMode = "Wie Aufnahme"
            ' "Nicht angegeben" und die aktuelle Fassung sind dasselbe Bild (ImageAdjustments.HdrStillVersion).
            copy.HdrStillVersion = Math.Min(0, copy.HdrStillVersion)
            Return FpxService.SerializeAdjustments(copy)
        End Function

        ' ── Die Schwelle gegen aeltere Fassungen (siehe FloorFormatVersion) ─────────────────

        ''' <summary>Die Teile der Wurzel, die diese Fassung selbst schreibt. Alles andere stammt aus
        ''' einer neueren und wird beim Schreiben unveraendert mitgenommen.</summary>
        Private Shared ReadOnly KnownRootElements As String() =
            {"source", "savedUtc", "catalog", "description", "imported", "adjustments", "variants", "versions"}
        Private Shared ReadOnly KnownRootAttributes As String() =
            {"version", "generator", "developedThumbnail", "edited"}

        Private Shared Function IsForeignRootPart(node As XObject) As Boolean
            Dim attribute = TryCast(node, XAttribute)
            If attribute IsNot Nothing Then
                Return Not attribute.IsNamespaceDeclaration AndAlso
                       Not (attribute.Name.Namespace = XNamespace.None AndAlso KnownRootAttributes.Contains(attribute.Name.LocalName))
            End If
            Dim element = TryCast(node, XElement)
            Return element IsNot Nothing AndAlso
                   Not (element.Name.Namespace = Ns AndAlso KnownRootElements.Contains(element.Name.LocalName))
        End Function

        ''' <summary>Abschriften der fremden Attribute und Elemente der Wurzel in der vorhandenen
        ''' Datei. Leer, wenn es keine gibt oder die Datei fehlt (Nothing). Der Schreiber baut die Wurzel aus
        ''' dem, was er kennt, neu; ohne diese Teile verloere er, was eine neuere Fassung dort
        ''' abgelegt hat.</summary>
        Private Shared Function ForeignRootParts(root As XElement) As List(Of XObject)
            Dim parts As New List(Of XObject)()
            If root Is Nothing Then Return parts
            For Each attribute In root.Attributes()
                If IsForeignRootPart(attribute) Then parts.Add(New XAttribute(attribute))
            Next
            For Each element In root.Elements()
                If IsForeignRootPart(element) Then parts.Add(New XElement(element))
            Next
            Return parts
        End Function

        ''' <summary>Ein Vermerk der Wurzel ("bearbeitet", entwickelte Kachel); Nothing ohne Datei oder
        ''' ohne ihn.</summary>
        Private Shared Function MarkFromRoot(root As XElement, attributeName As String) As Boolean?
            Dim value = root?.Attribute(attributeName)?.Value
            If value Is Nothing Then Return Nothing
            Return String.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
        End Function

        ''' <summary>Die Formatnummer fuer eine fertig gebaute Wurzel: 2 ohne, 3 mit Varianten, und
        ''' <see cref="FloorFormatVersion"/>, sobald sie etwas traegt, das eine Fassung vor der
        ''' Schwelle beim Schreiben verloere.</summary>
        Private Shared Function FormatVersionFor(root As XElement) As Integer
            If CarriesWhatOlderReadersLose(root) Then Return FloorFormatVersion
            Dim hasVariants = root.Element(Ns + "variants") IsNot Nothing OrElse root.Element(Ns + "versions") IsNot Nothing
            Return If(hasVariants, VariantsFormatVersion, FormatVersion)
        End Function

        Private Shared Function CarriesWhatOlderReadersLose(root As XElement) As Boolean
            If root Is Nothing Then Return False
            If root.Attributes().Any(Function(a) IsForeignRootPart(a)) Then Return True
            If root.Elements().Any(Function(e) IsForeignRootPart(e)) Then Return True
            If RecipeJsonNeedsFloor(root.Element(Ns + "adjustments")?.Value) Then Return True
            Dim block = If(root.Element(Ns + "variants"), root.Element(Ns + "versions"))
            If block IsNot Nothing Then
                For Each entry In block.Elements()
                    If RecipeJsonNeedsFloor(entry.Element(Ns + "adjustments")?.Value) Then Return True
                Next
            End If
            Return False
        End Function

        ''' <summary>Traegt dieses Rezept-JSON ein Feld, das diese Fassung nicht kennt, oder eines
        ''' aus <see cref="RecipeFieldsSinceFloor"/> mit einem anderen Wert als ein neues Rezept?
        ''' Unbekannte Felder zaehlen nur auf der obersten Ebene: dort steht jedes Feld, weil das
        ''' Rezept vollstaendig geschrieben wird. Die Felder nach der Schwelle zaehlen auch tiefer,
        ''' in Maskenebenen und Objekten: ein neuer Regler kann dort gesetzt sein, waehrend er oben
        ''' neutral steht.</summary>
        Friend Shared Function RecipeJsonNeedsFloor(json As String) As Boolean
            If String.IsNullOrWhiteSpace(json) Then Return False
            Dim recipe As System.Text.Json.Nodes.JsonObject
            Try
                recipe = TryCast(System.Text.Json.Nodes.JsonNode.Parse(json), System.Text.Json.Nodes.JsonObject)
            Catch
                Return False
            End Try
            If recipe Is Nothing Then Return False
            Dim known = KnownRecipeFields.Value
            For Each pair In recipe
                Dim neutral As System.Text.Json.Nodes.JsonNode = Nothing
                If Not known.TryGetValue(pair.Key, neutral) Then Return True
                If RecipeFieldsSinceFloor.Contains(pair.Key, StringComparer.OrdinalIgnoreCase) AndAlso
                   Not System.Text.Json.Nodes.JsonNode.DeepEquals(pair.Value, neutral) Then Return True
            Next
            For Each pair In recipe
                If NestedSinceFloorField(pair.Value, known, 0) Then Return True
            Next
            Return False
        End Function

        ''' <summary>Steht unterhalb der obersten Ebene ein Feld aus
        ''' <see cref="RecipeFieldsSinceFloor"/> mit einem anderen Wert als ein neues Rezept?
        ''' Tiefe begrenzt, wie bei jedem Lesen fremder Daten.</summary>
        Private Shared Function NestedSinceFloorField(node As System.Text.Json.Nodes.JsonNode,
                                                      known As Dictionary(Of String, System.Text.Json.Nodes.JsonNode),
                                                      depth As Integer) As Boolean
            If node Is Nothing OrElse depth > 16 OrElse RecipeFieldsSinceFloor.Length = 0 Then Return False
            Dim asObject = TryCast(node, System.Text.Json.Nodes.JsonObject)
            If asObject IsNot Nothing Then
                For Each pair In asObject
                    If NestedOnlyFieldSinceFloor(pair.Key, pair.Value) Then Return True
                    Dim neutral As System.Text.Json.Nodes.JsonNode = Nothing
                    If RecipeFieldsSinceFloor.Contains(pair.Key, StringComparer.OrdinalIgnoreCase) AndAlso
                       known.TryGetValue(pair.Key, neutral) AndAlso
                       Not System.Text.Json.Nodes.JsonNode.DeepEquals(pair.Value, neutral) Then Return True
                    If NestedSinceFloorField(pair.Value, known, depth + 1) Then Return True
                Next
                Return False
            End If
            Dim asArray = TryCast(node, System.Text.Json.Nodes.JsonArray)
            If asArray IsNot Nothing Then
                For Each item In asArray
                    If NestedSinceFloorField(item, known, depth + 1) Then Return True
                Next
            End If
            Return False
        End Function

        ''' <summary>Felder nach der Schwelle, die es nur TIEFER im Rezept gibt, nicht auf der obersten
        ''' Ebene, und die deshalb keinen Wert in einem neuen Rezept haben, mit dem sie sich vergleichen
        ''' liessen. Gesetzt (ungleich 0) zaehlen sie.
        '''
        ''' RefinementVersion (ObjectWarp, eine Verzerrung des Bildes oder eines Objekts): oertlich
        ''' verfeinerte Maschen des Verfluessigens fuer kleine Pinsel. Eine aeltere Fassung kennt sie
        ''' nicht, zeichnete die Verzerrung ohne sie und verloere sie beim naechsten Stern.
        ''' StrokeEdgeVersion (MaskedAdjustmentLayer): die Kante, nach der die Kontur einer Auswahl
        ''' rechnet. Eine aeltere Fassung zeichnete sie mit der alten Rechnung.
        ''' ResizeRotateBox (Groessenschritt der Geometrie): der Kasten dreht sich mit dem Bild. Steht
        ''' nur in der Datei, wenn es an ist; eine aeltere Fassung rechnete ohne es eine andere Groesse.
        ''' CalculationVersion (RetouchSpot): die Rechnung von Stempel und Verwischen am Bildrand und auf
        ''' halb durchsichtigen Stellen. Eine aeltere Fassung rechnete den Punkt wie bisher.</summary>
        Friend Shared ReadOnly NestedRecipeFieldsSinceFloor As String() = {"RefinementVersion", "StrokeEdgeVersion", "ResizeRotateBox", "CalculationVersion"}

        Private Shared Function NestedOnlyFieldSinceFloor(key As String, value As System.Text.Json.Nodes.JsonNode) As Boolean
            If Not NestedRecipeFieldsSinceFloor.Contains(key, StringComparer.OrdinalIgnoreCase) Then Return False
            Dim asValue = TryCast(value, System.Text.Json.Nodes.JsonValue)
            If asValue Is Nothing Then Return value IsNot Nothing
            Dim number As Double
            If asValue.TryGetValue(number) Then Return number <> 0
            Return True
        End Function

        ''' <summary>Die Felder, die diese Fassung schreibt, mit ihrem Wert in einem neuen Rezept.
        ''' Gross und klein wie beim Lesen gleich (PropertyNameCaseInsensitive).</summary>
        Private Shared ReadOnly KnownRecipeFields As New Lazy(Of Dictionary(Of String, System.Text.Json.Nodes.JsonNode))(
            Function()
                Dim result As New Dictionary(Of String, System.Text.Json.Nodes.JsonNode)(StringComparer.OrdinalIgnoreCase)
                Dim neutral = TryCast(System.Text.Json.Nodes.JsonNode.Parse(FpxService.SerializeAdjustments(New ImageAdjustments())),
                                      System.Text.Json.Nodes.JsonObject)
                If neutral IsNot Nothing Then
                    For Each pair In neutral
                        result(pair.Key) = pair.Value?.DeepClone()
                    Next
                End If
                Return result
            End Function)

        ''' <summary>Der Katalog fuer das Schreiben nach einer fremden Aenderung: jedes Feld, das auf
        ''' der Platte anders ist als beim Lesen, kommt von der Platte (es ist juenger als unser
        ''' Stand), jedes andere aus der eigenen Datenbank.</summary>
        Private Shared Function MergeCatalog(opened As RawSidecarCatalogData, disk As RawSidecarCatalogData,
                                             own As RawSidecarCatalogData) As RawSidecarCatalogData
            If disk Is Nothing Then Return own
            Dim result As New RawSidecarCatalogData With {
                .Rating = own?.Rating, .IsFavorite = own?.IsFavorite, .ColorLabel = own?.ColorLabel,
                .Keywords = If(own?.Keywords, New List(Of String)()), .HasKeywords = own IsNot Nothing AndAlso own.HasKeywords,
                .PickState = own?.PickState}
            If disk.Rating.HasValue AndAlso Not Nullable.Equals(disk.Rating, opened?.Rating) Then result.Rating = disk.Rating
            If disk.IsFavorite.HasValue AndAlso Not Nullable.Equals(disk.IsFavorite, opened?.IsFavorite) Then result.IsFavorite = disk.IsFavorite
            If disk.ColorLabel IsNot Nothing AndAlso
               Not String.Equals(disk.ColorLabel, opened?.ColorLabel, StringComparison.OrdinalIgnoreCase) Then result.ColorLabel = disk.ColorLabel
            If disk.PickState.HasValue AndAlso Not Nullable.Equals(disk.PickState, opened?.PickState) Then result.PickState = disk.PickState
            If disk.HasKeywords AndAlso
               (opened Is Nothing OrElse Not opened.HasKeywords OrElse Not SameKeywords(disk.Keywords, opened.Keywords)) Then
                result.Keywords = disk.Keywords.ToList()
                result.HasKeywords = True
            End If
            Return result
        End Function

        Private Shared Function SameKeywords(a As List(Of String), b As List(Of String)) As Boolean
            Dim left = New HashSet(Of String)(If(a, New List(Of String)()), StringComparer.OrdinalIgnoreCase)
            Return left.SetEquals(If(b, New List(Of String)()))
        End Function

        ''' <summary>Nach einer uebernommenen fremden Aenderung: die Datenbank holt den Katalogblock
        ''' aus der Datei nach, wie der Katalogindex es tut. Nur RAW und PSD tragen einen.</summary>
        Private Shared Sub SyncCatalogFromFile(file As String)
            If Not IsReadOnlyFormat(file) Then Return
            Try
                LibraryService.Instance.ImportFpxmpCatalogData(file)
            Catch ex As Exception
                DiagnosticLogService.LogException("Sidecar.SyncCatalog", ex)
            End Try
        End Sub

        ''' <summary>Legt die fremde Fassung neben die Begleitdatei, unter dem ersten freien Namen
        ''' aus <see cref="OtherVersionPaths"/>. Liegt dieselbe Fassung dort schon, bleibt es bei
        ''' der einen. Atomar ueber eine Nachbardatei und ein Umbenennen, das nichts ersetzt.
        ''' Nothing, wenn alle Namen mit anderen Fassungen belegt sind oder das Schreiben scheitert:
        ''' dann darf der Aufrufer nicht schreiben.</summary>
        Private Shared Function PreserveOtherVersion(sidecar As String, bytes As Byte()) As String
            If bytes Is Nothing Then Return Nothing
            Dim imagePath = sidecar.Substring(0, sidecar.Length - Extension.Length)
            For Each candidate In OtherVersionPaths(imagePath).Take(MaxOtherVersions)
                Dim temp As String = Nothing
                Try
                    If CompanionExists(candidate) Then
                        If File.ReadAllBytes(candidate).AsSpan().SequenceEqual(bytes) Then Return candidate
                        Continue For
                    End If
                    temp = ImageProcessor.AtomicSiblingPath(candidate)
                    Using fs = New FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)
                        fs.Write(bytes, 0, bytes.Length)
                        fs.Flush(flushToDisk:=True)
                    End Using
                    ImageProcessor.CarryOverFileMode(sidecar, temp)
                    File.Move(temp, candidate, overwrite:=False)
                    Return candidate
                Catch ex As Exception
                    DiagnosticLogService.LogException("Sidecar.PreserveOther", ex)
                    Try
                        If temp IsNot Nothing AndAlso File.Exists(temp) Then File.Delete(temp)
                    Catch
                    End Try
                    ' Entstand der Name eben von aussen, wird der naechste versucht; jeder andere
                    ' Fehler (keine Rechte, Freigabe weg) trifft auch die uebrigen.
                    If temp Is Nothing OrElse Not File.Exists(candidate) Then Return Nothing
                End Try
            Next
            Return Nothing
        End Function

        ''' <summary>Haelt Lesen und Schreiben dieser Begleitdatei gegen andere Prozesse dieser
        ''' Anwendung zusammen: eine benannte Sperre, deren Name aus dem aufgeloesten Pfad entsteht.
        ''' Sie ist auf demselben Faden mehrfach zu nehmen, die verschachtelten Schreiber (Katalog aus
        ''' der Datenbank, Varianten) duerfen sie also erneut verlangen. Nothing, wenn sie nach
        ''' <see cref="CrossProcessLockTimeoutMs"/> noch belegt ist: dann wird nicht geschrieben.
        ''' Gibt es auf der Plattform keine benannten Sperren, bleibt es beim Vergleich vor dem
        ''' Umbenennen (ein Leerobjekt).</summary>
        Private Shared Function LockAcrossProcesses(rawPath As String) As IDisposable
            Dim sidecar = SidecarPathFor(rawPath)
            Dim key As String
            Try
                key = Path.GetFullPath(ImageProcessor.ResolveWriteTarget(sidecar))
            Catch
                key = sidecar
            End Try
            If PathIdentity.IgnoresCase Then key = key.ToUpperInvariant()
            Dim name = "FerrumPix.Sidecar." & Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).Substring(0, 40)
            Dim mutex As Threading.Mutex
            Try
                mutex = New Threading.Mutex(False, name)
            Catch ex As Exception
                DiagnosticLogService.LogException("Sidecar.CrossProcessLock", ex)
                Return New CrossProcessLock(Nothing)
            End Try
            Try
                If Not mutex.WaitOne(CrossProcessLockTimeoutMs) Then
                    mutex.Dispose()
                    DiagnosticLogService.LogAlways("Sidecar.CrossProcessLock", $"belegt, nicht geschrieben: {Path.GetFileName(sidecar)}")
                    Return Nothing
                End If
            Catch ex As Threading.AbandonedMutexException
                ' Ein anderer Prozess endete, waehrend er sie hielt: sie gehoert jetzt uns, und die
                ' Datei ist dank des atomaren Schreibens trotzdem ganz.
            End Try
            Return New CrossProcessLock(mutex)
        End Function

        Private Const CrossProcessLockTimeoutMs As Integer = 10000

        Private NotInheritable Class CrossProcessLock
            Implements IDisposable
            Private _mutex As Threading.Mutex

            Public Sub New(mutex As Threading.Mutex)
                _mutex = mutex
            End Sub

            Public Sub Dispose() Implements IDisposable.Dispose
                Dim held = _mutex
                _mutex = Nothing
                If held Is Nothing Then Return
                Try
                    held.ReleaseMutex()
                Catch ex As Exception
                    DiagnosticLogService.LogException("Sidecar.CrossProcessLock", ex)
                End Try
                held.Dispose()
            End Sub
        End Class

        ''' <summary>Der Datenbankstand wird erst unter der Schreibsperre gelesen, damit ein
        ''' wartender Schreiber keinen aelteren Katalogstand nach einem neueren zurueckschreibt.</summary>
        ''' <param name="changed">Was der Anwender eben gesetzt oder geleert hat: es kommt in jedem Fall
        ''' in die Datei, auch leer.</param>
        ''' <param name="favoriteChanged">Dasselbe fuer den Favoriten.</param>
        ''' <param name="removedKeywords">Eben entfernte Stichwoerter.</param>
        Friend Shared Function TryWriteCatalogFromLibrary(rawPath As String, library As LibraryService,
                                                          Optional changed As CatalogField = CatalogField.None,
                                                          Optional favoriteChanged As Boolean = False,
                                                          Optional removedKeywords As IEnumerable(Of String) = Nothing) As Boolean
            If String.IsNullOrWhiteSpace(rawPath) OrElse Not IsReadOnlyFormat(rawPath) OrElse library Is Nothing Then Return False
            SyncLock _writeLock
                Using crossLock = LockAcrossProcesses(rawPath)
                    If crossLock Is Nothing Then Return False
                    Dim catalog = library.GetSidecarCatalogDataForWrite(rawPath, changed, favoriteChanged, removedKeywords)
                    If (changed And CatalogField.Rating) <> 0 Then catalog.Rating = catalog.Rating.GetValueOrDefault()
                    If (changed And CatalogField.ColorLabel) <> 0 Then catalog.ColorLabel = If(catalog.ColorLabel, "")
                    If (changed And CatalogField.PickState) <> 0 Then catalog.PickState = catalog.PickState.GetValueOrDefault()
                    Return TryWriteCatalogData(rawPath, catalog)
                End Using
            End SyncLock
        End Function

        ''' <summary>Schreibt eine bewusste Katalogaenderung in die .fpxmp und erhaelt dabei das
        ''' vorhandene Bearbeitungsrezept. Gibt es noch keine Sidecar, wird eine mit neutralem Rezept
        ''' angelegt - Katalogdaten sind seit Formatversion 2 selbst ein legitimer Sidecar-Inhalt.
        ''' Entwickelt wird eine RAW damit weiter wie ohne Datei (<see cref="ApplyRulesOnRead"/>).
        '''
        ''' EINE VORHANDENE, ABER NICHT LESBARE DATEI BLEIBT UNANGETASTET, und das Ergebnis ist False.
        ''' Defektes XML, eine Formatversion aus einer neueren Fassung, ein unlesbares Rezept oder ein
        ''' gerade nicht erreichbarer Speicher: in jedem dieser Faelle steckt vielleicht eine ganze
        ''' Entwicklung in der Datei. Frueher wurde daraus ein neutrales Rezept, und ein einziger
        ''' Stern ersetzte sie endgueltig. Die Katalogaenderung steht dann nur in der Datenbank.</summary>
        Public Shared Function TryWriteCatalog(rawPath As String, rating As Integer, isFavorite As Boolean, colorLabel As String,
                                               keywords As IEnumerable(Of String),
                                               Optional pickState As Integer = 0) As Boolean
            Return TryWriteCatalogData(rawPath, New RawSidecarCatalogData With {
                .Rating = Math.Max(0, Math.Min(5, rating)),
                .IsFavorite = isFavorite,
                .ColorLabel = If(colorLabel, "").Trim(),
                .Keywords = NormalizeKeywords(keywords),
                .HasKeywords = True,
                .PickState = LibraryService.NormalizePickState(pickState)})
        End Function

        ''' <summary>Wie <see cref="TryWriteCatalog"/>. Eine Angabe, die Nothing ist, hat der Anwender nie
        ''' angefasst (<see cref="CatalogNode"/>).</summary>
        Private Shared Function TryWriteCatalogData(rawPath As String, catalog As RawSidecarCatalogData) As Boolean
            If String.IsNullOrWhiteSpace(rawPath) OrElse Not IsReadOnlyFormat(rawPath) Then Return False
            ' Lesen und Schreiben unter DERSELBEN Sperre: sonst kann ein anderer Schreiber dieser
            ' Anwendung die Datei zwischen beiden aendern, und sie wuerde mit dem alten Rezept ersetzt.
            ' Dazu die Sperre ueber Prozesse hinweg (LockAcrossProcesses).
            SyncLock _writeLock
                Using crossLock = LockAcrossProcesses(rawPath)
                    If crossLock Is Nothing Then Return False
                    Dim variantId As String = Nothing
                    Dim file = VariantKey.Split(rawPath, variantId)
                    If variantId.Length > 0 Then
                        Return WriteVariantCatalog(file, variantId, catalog)
                    End If
                    Dim adjustments As ImageAdjustments = Nothing
                    Dim state = ReadStoredRecipe(rawPath, adjustments)
                    If state = SidecarReadResult.Unreadable Then Return False
                    If state = SidecarReadResult.Missing Then adjustments = New ImageAdjustments()
                    ' Hiess es "fehlt", wird nur angelegt, wenn am Ziel noch immer nichts liegt: eine Datei,
                    ' die ein anderes Programm inzwischen hingelegt hat, wird nicht ersetzt.
                    Return TryWriteCore(rawPath, adjustments, catalog, Nothing, Nothing,
                                        requireAbsent:=state = SidecarReadResult.Missing)
                End Using
            End SyncLock
        End Function

        ''' <summary>Liest das Rezept, aendert es und schreibt es zurueck, alles unter EINER Sperre wie
        ''' beim Katalog. Fuer Aufrufer, die ein vorhandenes Rezept ergaenzen statt es zu ersetzen (etwa
        ''' einen Drehschritt anhaengen): sonst koennte ein anderer Schreiber dieser Anwendung die Datei
        ''' zwischen Lesen und Schreiben aendern, und seine Aenderung waere weg.
        '''
        ''' Eine unlesbare Datei bleibt unangetastet (False). Fehlt sie, kommt das Rezept aus
        ''' <paramref name="createWhenMissing"/> und wird nur angelegt, wenn dort noch immer nichts
        ''' liegt.</summary>
        Public Shared Function TryModifyRecipe(rawPath As String, createWhenMissing As Func(Of ImageAdjustments),
                                               modify As Action(Of ImageAdjustments),
                                               Optional developedThumbnail As Boolean? = Nothing,
                                               Optional edited As Boolean? = Nothing) As Boolean
            Return TryModifyRecipeCore(rawPath, createWhenMissing, modify, developedThumbnail, edited) = ModifyRecipeResult.Written
        End Function

        ''' <summary>Was <see cref="TryModifyRecipeDetailed"/> herausbekam. Unreadable steht fuer sich,
        ''' weil der Aufrufer es anders melden soll als einen Schreibfehler: dort liegt eine Datei, die
        ''' wir nicht verstehen und deshalb nicht anfassen.</summary>
        Public Enum ModifyRecipeResult
            Written
            Unreadable
            Failed
        End Enum

        ''' <summary>Wie <see cref="TryModifyRecipe"/>, sagt aber, warum nichts geschrieben wurde.
        ''' <paramref name="decideEdited"/> entscheidet den Vermerk "bearbeitet" am FERTIGEN Rezept,
        ''' nach <paramref name="modify"/>, und geht vor <paramref name="edited"/>.</summary>
        Public Shared Function TryModifyRecipeDetailed(rawPath As String, createWhenMissing As Func(Of ImageAdjustments),
                                                       modify As Action(Of ImageAdjustments),
                                                       Optional developedThumbnail As Boolean? = Nothing,
                                                       Optional edited As Boolean? = Nothing,
                                                       Optional decideEdited As Func(Of ImageAdjustments, Boolean) = Nothing) As ModifyRecipeResult
            Return TryModifyRecipeCore(rawPath, createWhenMissing, modify, developedThumbnail, edited, decideEdited)
        End Function

        ''' <paramref name="createWhenMissing"/> laeuft NUR, wenn die Datei fehlt. Er darf also teuer
        ''' sein (die Startwerte einer RAW kommen aus ihren Metadaten), ein vorhandenes Rezept kostet
        ''' ihn nicht.
        Private Shared Function TryModifyRecipeCore(rawPath As String, createWhenMissing As Func(Of ImageAdjustments),
                                                    modify As Action(Of ImageAdjustments),
                                                    developedThumbnail As Boolean?,
                                                    edited As Boolean?,
                                                    Optional decideEdited As Func(Of ImageAdjustments, Boolean) = Nothing) As ModifyRecipeResult
            If String.IsNullOrWhiteSpace(rawPath) OrElse createWhenMissing Is Nothing OrElse modify Is Nothing Then Return ModifyRecipeResult.Failed
            Dim held As IDisposable = Nothing
            Try
                ' Traegt die Datei kein Rezept, liest ReadRecipe unten die Startwerte samt Farbfakten.
                ' Formate, die dafuer entpackt werden, warten an der Decode-Schleuse; das soll nicht
                ' unter der Schreibsperre geschehen. Einmal vorab gelesen, sind sie gemerkt.
                If DevelopsWithStartValues(rawPath) Then CaptureWhiteBalanceService.ForRawFile(VariantKey.FileOf(rawPath))
                held = CatalogFileBatch.Reserve(rawPath)
                ' Die Sperre im Prozess, die ueber Prozesse hinweg und der Vergleich vor dem
                ' Umbenennen (siehe den Block bei TryWriteChecked). Aendert ein anderes Programm die
                ' Datei zwischen Lesen und Schreiben, wird neu gelesen und die Aenderung noch einmal
                ' auf den neuen Stand gelegt, statt seinen Stand zu ersetzen.
                SyncLock _writeLock
                    Using crossLock = LockAcrossProcesses(rawPath)
                        If crossLock Is Nothing Then Return ModifyRecipeResult.Failed
                        For attempt = 1 To MaxWriteAttempts
                            ' Der Stand VOR dem Lesen: aendert sich die Datei dazwischen, faellt das
                            ' beim Vergleich vor dem Umbenennen auf.
                            Dim captured = CaptureStamp(rawPath, parse:=False)
                            Dim adjustments As ImageAdjustments = Nothing
                            Dim state = ReadRecipe(rawPath, adjustments)
                            If state = SidecarReadResult.Unreadable Then Return ModifyRecipeResult.Unreadable
                            If state = SidecarReadResult.Missing Then adjustments = createWhenMissing()
                            If adjustments Is Nothing Then Return ModifyRecipeResult.Failed
                            modify(adjustments)
                            If decideEdited IsNot Nothing Then edited = decideEdited(adjustments)
                            Dim variantId As String = Nothing
                            Dim file = VariantKey.Split(rawPath, variantId)
                            Dim written As Boolean
                            If variantId.Length > 0 Then
                                ' Eine Variante ohne Begleitdatei gibt es nicht; "fehlt" heisst hier, dass
                                ' es nichts zu aendern gibt.
                                If state <> SidecarReadResult.Read Then Return ModifyRecipeResult.Failed
                                Dim variantResult = WriteVariantRecipe(file, variantId, adjustments, edited, guard:=captured)
                                If variantResult = ModifyRecipeResult.Unreadable Then Return variantResult
                                written = variantResult = ModifyRecipeResult.Written
                            Else
                                Dim catalog = LibraryService.Instance.GetSidecarCatalogDataForWrite(rawPath)
                                written = TryWriteCore(rawPath, adjustments, catalog, developedThumbnail, edited,
                                                       requireAbsent:=state = SidecarReadResult.Missing, guard:=captured)
                            End If
                            If written Then Return ModifyRecipeResult.Written
                            If CaptureStamp(rawPath, parse:=False).SameContentAs(captured) Then Return ModifyRecipeResult.Failed
                            DiagnosticLogService.LogAlways("Sidecar.ModifyRecipe",
                                $"waehrend des Schreibens von aussen geaendert, Versuch {attempt}: {Path.GetFileName(SidecarPathFor(file))}")
                        Next
                        Return ModifyRecipeResult.Failed
                    End Using
                End SyncLock
            Catch ex As Exception
                DiagnosticLogService.LogException("Sidecar.ModifyRecipe", ex)
                Return ModifyRecipeResult.Failed
            Finally
                held?.Dispose()
            End Try
        End Function

        ''' <param name="description">Titel und die uebrigen beschreibenden Felder. Nothing laesst den
        ''' Block der vorhandenen Datei stehen: jeder andere Schreiber (Rezept, Sterne, Stichwoerter)
        ''' kennt ihn nicht, und er stammt nicht aus der Datenbank wie der Katalogblock.</param>
        ''' <param name="guard">Der Stand, auf dem der Aufrufer seine Entscheidung gebaut hat. Liegt
        ''' unmittelbar vor dem Umbenennen etwas anderes auf der Platte, wird nichts ersetzt und das
        ''' Ergebnis ist False; der Aufrufer liest dann neu (siehe WriteChecked).</param>
        Private Shared Function TryWriteCore(rawPath As String, adjustments As ImageAdjustments,
                                             catalog As RawSidecarCatalogData,
                                             developedThumbnail As Boolean?,
                                             edited As Boolean?,
                                             Optional requireAbsent As Boolean = False,
                                             Optional description As ImageDescription = Nothing,
                                             Optional imported As ForeignCatalogService.ImportedMetadata = Nothing,
                                             Optional variants As VariantSet = Nothing,
                                             Optional guard As SidecarStamp = Nothing) As Boolean
            If String.IsNullOrWhiteSpace(rawPath) OrElse adjustments Is Nothing Then Return False
            ' Die Sperre ueber Prozesse hinweg nehmen die Aufrufer: sie muss schon ueber ihrem Lesen liegen.
            SyncLock _writeLock
                Dim temp As String = Nothing
                Dim target As String = Nothing
                Try
                    ' Die geparkten Varianten kennt kein anderer Schreiber (Rezept, Sterne,
                    ' Stichwoerter): ohne Vorgabe bleibt der Block der vorhandenen Datei stehen.
                    '
                    ' ALLES, WAS STEHEN BLEIBT, KOMMT AUS EINEM LESEVORGANG. Scheitert er, wird nicht
                    ' geschrieben: sonst fehlten der neuen Datei der Vermerk "bearbeitet", die Varianten
                    ' oder der Titel, nur weil das Netzlaufwerk einen Moment nicht antwortete.
                    Dim present As XElement = Nothing
                    Dim presentPath = SidecarPathFor(rawPath)
                    If ProbeSidecar(presentPath) <> SidecarReadResult.Missing Then
                        present = XDocument.Load(presentPath).Root
                        If present Is Nothing OrElse present.Name <> Ns + "recipe" Then Return False
                    End If
                    Dim keepVariants = variants
                    If keepVariants Is Nothing AndAlso present IsNot Nothing AndAlso
                       Not TryParseVariants(present, keepVariants) Then Return False
                    Dim variantsBlock = VariantsNode(keepVariants)
                    Dim carriesDescription = IsReadOnlyFormat(rawPath)
                    Dim keepDescription = If(description, If(carriesDescription, DescriptionFromRoot(present), Nothing))
                    Dim keepImported = If(imported, If(carriesDescription, ImportedFromRoot(present), Nothing))
                    Dim keepDevelopedThumbnail = If(developedThumbnail.HasValue, developedThumbnail.Value,
                                                    MarkFromRoot(present, DevelopedThumbnailAttribute).GetValueOrDefault())
                    ' Der Vermerk "bearbeitet" bleibt, wie er war, wenn der Schreiber ihn nicht nennt
                    ' (Katalog: Sterne, Etikett, Stichwoerter). Fehlte er in einer aelteren Datei,
                    ' fehlt er weiter: dann entscheidet beim Lesen der Vergleich (IsEditedFile).
                    Dim keepEdited = If(edited.HasValue, edited, MarkFromRoot(present, EditedAttribute))
                    ' HIER wird entschieden, was der Vermerk ueber gebackene Vorgaenge BEDEUTET.
                    ' Neben dieser Datei liegt kein einziges Pixel: die Quelle bleibt unangetastet,
                    ' und beim naechsten Oeffnen wird sie neu entwickelt. Also sind Entrauschen,
                    ' Objektentfernen, Retusche und Striche dort NICHT drin, sondern noch anzuwenden.
                    ' Der Editor kann das nicht setzen - er weiss beim Entrauschen noch nicht, ob
                    ' spaeter eine .fpxmp oder eine .fpx daraus wird.
                    Dim sidecarAdj = adjustments.Clone()
                    sidecarAdj.MarkBakedOperationsOpen()
                    StampHdrStill(rawPath, sidecarAdj, keepEdited)
                    Dim json = FpxService.SerializeAdjustments(sidecarAdj)
                    ' Den Katalogblock tragen nur RAW und PSD. Sterne, Etikett und Stichwoerter eines
                    ' JPG oder PNG stehen in der Datenbank und je nach Einstellung in der Datei oder
                    ' ihrer XMP; ein zweiter Ort in der .fpxmp gaebe dem Katalogindex eine neue
                    ' Vorrangfrage, und das Rezept liesse sich nicht mehr samt Datei entfernen
                    ' (TryRemoveRecipe).
                    Dim catalogBlock = If(IsReadOnlyFormat(rawPath), CatalogNode(catalog, present, omitUnknown:=True), Nothing)
                    Dim doc = New XDocument(
                        New XDeclaration("1.0", "utf-8", Nothing),
                        New XElement(Ns + "recipe",
                            New XAttribute("version", If(variantsBlock Is Nothing, FormatVersion, VariantsFormatVersion)),
                            New XAttribute("generator", "FerrumPix"),
                            If(keepDevelopedThumbnail, New XAttribute(DevelopedThumbnailAttribute, "true"), Nothing),
                            If(keepEdited.HasValue, New XAttribute(EditedAttribute, If(keepEdited.Value, "true", "false")), Nothing),
                            New XElement(Ns + "source",
                                New XAttribute("fileName", Path.GetFileName(rawPath))),
                            New XElement(Ns + "savedUtc", DateTime.UtcNow.ToString("O")),
                            catalogBlock,
                            DescriptionNode(keepDescription),
                            ImportedNode(keepImported),
                            New XElement(Ns + "adjustments",
                                New XAttribute("format", "fpx-json"),
                                New XCData(json)),
                            variantsBlock))
                    ' Was eine neuere Fassung an die Wurzel gehaengt hat, kennt hier niemand und baut
                    ' es deshalb auch nicht neu: es geht unveraendert mit (siehe ForeignRootParts).
                    doc.Root.Add(ForeignRootParts(present))
                    doc.Root.SetAttributeValue("version", FormatVersionFor(doc.Root))

                    target = SidecarPathFor(rawPath)
                    ' Eine Nachbardatei je Vorgang: eine feste ".tmp" teilten sich zwei Instanzen, die
                    ' dieselbe Datei gleichzeitig schreiben, und eine haengte die halbe der anderen um.
                    ' Durch einen symbolischen Verweis hindurch schreiben und die Zugriffsrechte der
                    ' alten Datei behalten, wie jedes atomare Schreiben (ImageProcessor.WriteFileAtomic).
                    Dim finalTarget = ImageProcessor.ResolveWriteTarget(target)
                    temp = ImageProcessor.AtomicSiblingPath(finalTarget)
                    Using fs = New FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)
                        Using writer = XmlWriter.Create(fs, New XmlWriterSettings With {.Indent = True})
                            doc.Save(writer)
                        End Using
                        ' Bis auf die Platte, bevor umbenannt wird: sonst kann nach einem
                        ' Stromausfall der neue Name gelten und der Inhalt fehlen.
                        fs.Flush(flushToDisk:=True)
                    End Using
                    ImageProcessor.CarryOverFileMode(finalTarget, temp)
                    ' Unmittelbar vor dem Umbenennen: liegt noch der Stand da, auf dem der Aufrufer
                    ' entschieden hat? Sonst hat ein anderes Programm geschrieben, und dessen Fassung
                    ' wird nicht ersetzt.
                    If guard IsNot Nothing AndAlso Not CaptureStamp(rawPath, parse:=False).SameContentAs(guard) Then
                        DiagnosticLogService.LogAlways("Sidecar.Write",
                            $"vor dem Umbenennen von aussen geaendert, nicht ersetzt: {Path.GetFileName(target)}")
                        File.Delete(temp)
                        Return False
                    End If
                    ' Ohne Ueberschreiben wirft Move, wenn am Ziel inzwischen eine Datei liegt.
                    File.Move(temp, finalTarget, overwrite:=Not requireAbsent)
                    ' Den gemerkten Drehwinkel verwerfen, statt auf einen geaenderten Zeitstempel zu
                    ' hoffen: zwei Schreibvorgaenge kurz hintereinander koennen auf grob aufloesenden
                    ' Dateisystemen dieselbe mtime tragen.
                    ForgetDisplayFacts(target)
                    Return True
                Catch ex As Exception
                    If requireAbsent AndAlso target IsNot Nothing AndAlso File.Exists(target) Then
                        ' Kein Fehler, sondern der vereinbarte Ausgang: der Aufrufer hatte "fehlt"
                        ' gelesen, und inzwischen liegt dort eine Datei. Sie bleibt, wie sie ist.
                        DiagnosticLogService.LogAlways("Sidecar.Write",
                            $"inzwischen vorhanden, nicht ersetzt: {Path.GetFileName(target)}")
                    Else
                        DiagnosticLogService.LogException("Sidecar.Write", ex)
                    End If
                    Try
                        If temp IsNot Nothing AndAlso File.Exists(temp) Then File.Delete(temp)
                    Catch
                    End Try
                    Return False
                End Try
            End SyncLock
        End Function

        ''' <summary>Der Katalogblock, wie er in der Datei steht: fuer die Standardvariante unter dem
        ''' Wurzelelement, fuer jede zusaetzliche Variante in ihrem Eintrag.
        '''
        ''' SCHWEIGEN STATT LEER: ein leerer Wert heisst hier "bewusst entfernt" und geht beim Einlesen
        ''' jeder anderen Quelle vor. Sterne, Etikett und Markierung, die der Anwender nie angefasst hat
        ''' (Nothing), fehlen deshalb ganz, sonst sperrte die erste Angabe an einer RAW die uebrigen aus
        ''' ihrer noch nicht gelesenen Beistelldatei.</summary>
        ''' <param name="present">Die Wurzel der vorhandenen Datei. Steht die Angabe dort schon, wird sie
        ''' ausdruecklich geleert und nicht weggelassen.</param>
        ''' <param name="omitUnknown">Nur fuer die Standardvariante: eine zusaetzliche hat keine andere
        ''' Quelle als ihren Eintrag.</param>
        Private Shared Function CatalogNode(catalog As RawSidecarCatalogData, Optional present As XElement = Nothing,
                                            Optional omitUnknown As Boolean = False) As XElement
            Dim presentCatalog = present?.Element(Ns + "catalog")
            Dim omits = Function(name As String, unknown As Boolean) omitUnknown AndAlso catalog IsNot Nothing AndAlso
                                                                     unknown AndAlso presentCatalog?.Element(Ns + name) Is Nothing
            Dim keywordsNode = New XElement(Ns + "keywords")
            For Each keyword In NormalizeKeywords(catalog?.Keywords)
                keywordsNode.Add(New XElement(Ns + "keyword", keyword))
            Next
            Dim safeRating = Math.Max(0, Math.Min(5, If(catalog Is Nothing, 0, catalog.Rating.GetValueOrDefault())))
            Dim isFavorite = catalog IsNot Nothing AndAlso catalog.IsFavorite.GetValueOrDefault()
            Dim node = New XElement(Ns + "catalog",
                New XElement(Ns + "rating", safeRating.ToString(Globalization.CultureInfo.InvariantCulture)),
                New XElement(Ns + "favorite", If(isFavorite, "true", "false")),
                New XElement(Ns + "colorLabel", If(catalog?.ColorLabel, "").Trim()),
                New XElement(Ns + "pick", LibraryService.NormalizePickState(
                    If(catalog Is Nothing, 0, catalog.PickState.GetValueOrDefault())).ToString(Globalization.CultureInfo.InvariantCulture)),
                keywordsNode)
            If omits("rating", Not (catalog?.Rating).HasValue) Then node.Element(Ns + "rating").Remove()
            If omits("colorLabel", catalog?.ColorLabel Is Nothing) Then node.Element(Ns + "colorLabel").Remove()
            If omits("pick", Not (catalog?.PickState).HasValue) Then node.Element(Ns + "pick").Remove()
            Return node
        End Function

        ''' <summary>Der Katalogblock fuer den Eintrag einer zusaetzlichen Variante: was in
        ''' <paramref name="source"/> fehlt, steht darin leer. Rueckt sie auf, gaelten sonst die Angaben der
        ''' geloeschten Standardvariante weiter.</summary>
        Private Shared Function CompleteCatalog(source As XElement) As XElement
            Dim result = New XElement(source)
            For Each neutral In CatalogNode(Nothing).Elements()
                If neutral.Name <> Ns + "keywords" AndAlso result.Element(neutral.Name) Is Nothing Then result.Add(neutral)
            Next
            Return result
        End Function

        ''' <summary>Die gemerkten Werte dieser Begleitdatei verwerfen, die der Standardvariante und
        ''' die jeder zusaetzlichen: statt auf einen geaenderten Zeitstempel zu hoffen.</summary>
        Private Shared Sub ForgetDisplayFacts(sidecar As String)
            Dim ignored As CachedDisplayFacts = Nothing
            _displayFactsCache.TryRemove(sidecar, ignored)
            For Each key In _displayFactsCache.Keys
                If key.Length > sidecar.Length AndAlso key.StartsWith(sidecar, PathIdentity.Comparison) AndAlso
                   VariantKey.IsVariant(key) Then _displayFactsCache.TryRemove(key, ignored)
            Next
            Dim ignoredList As CachedVariantList = Nothing
            _variantListCache.TryRemove(sidecar, ignoredList)
            FolderRecipeListing.Discard(Path.GetDirectoryName(sidecar))
        End Sub

        Private Shared Function NormalizeKeywords(keywords As IEnumerable(Of String)) As List(Of String)
            Return If(keywords, Enumerable.Empty(Of String)()).
                Select(Function(value) If(value, "").Trim()).
                Where(Function(value) value.Length > 0).
                Distinct(StringComparer.OrdinalIgnoreCase).
                ToList()
        End Function

        ' ── Mitwandern bei Dateioperationen ──────────────────────────────────────
        ' Wie XMP-Sidecars ueblicherweise: Verschieben/Kopieren/Umbenennen/Loeschen der Bilddatei
        ' nimmt die Begleitdateien mit, und zwar ALLE drei: die eigene .fpxmp, die fremde XMP in der
        ' angehaengten Form ("foto.cr2.xmp") und in der ersetzten Form ("foto.xmp"). Frueher ging
        ' nur die .fpxmp mit; Bewertung, Stichwoerter und eine fremde Entwicklung blieben am alten
        ' Ort liegen und wurden am neuen nicht mehr gefunden. Dazu kommen die .fpdnz, die
        ' .rrdata eines anderen Entwicklers samt ihren virtuellen Kopien (CarryRrdataFiles) und die
        ' Duplikate aus darktable samt .dtdata (CarryDarktableFiles).
        '
        ' Die fremde XMP zaehlt in jeder Schreibweise der Endung ("foto.cr2.XMP", "foto.Xmp"), nur
        ' der Name davor muss gleich sein (XmpSidecarService.ExistingXmpPath). Sie wandert unter der
        ' Endung, die sie hatte, und eine XMP am Ziel gilt auch in anderer Schreibweise als belegt.
        '
        ' Ein Fehler an einer Begleitdatei laesst die Hauptoperation stehen (sie ist schon geschehen),
        ' wird protokolliert und als Pfad an den Aufrufer zur sichtbaren Meldung zurueckgegeben.
        '
        ' DIE ERSETZTE FORM KANN MEHREREN DATEIEN GEHOEREN: "foto.xmp" passt zu foto.cr2 UND foto.jpg.
        ' Sie wird deshalb nur verschoben oder geloescht, wenn keine andere Datei desselben Stamms
        ' am alten Ort bleibt; sonst kopiert beziehungsweise stehen gelassen. Eine vorhandene XMP am
        ' Ziel wird nie ueberschrieben: sie gehoert dort womoeglich einer anderen Datei.

        Public Shared Function AccompanyMove(sourcePath As String, targetPath As String) As List(Of String)
            Dim failed As New List(Of String)()
            ' Die Bilddatei hat der Aufrufer schon verschoben; die Listen des Stapels erfahren es.
            NoteInBatch(sourcePath, added:=False)
            NoteInBatch(targetPath, added:=True)
            ' Nur die Schreibweise geaendert, und der alte Name fuehrt weiter zur Datei: das Laufwerk
            ' unterscheidet Gross und Klein nicht. Die Wege unten saehen dann jeden Begleiter schon am
            ' Ziel liegen, und als bytegleiche Dublette geloescht waere es der einzige.
            If CaseOnlyRename.DiffersOnlyInCase(sourcePath, targetPath) AndAlso File.Exists(sourcePath) Then
                Return RenameCompanionsInPlace(sourcePath, targetPath)
            End If
            Try
                Dim sidecar = SidecarPathFor(sourcePath)
                ' Ueber StagedFileTransfer: unter dem Endnamen liegt nie eine halbe Datei.
                If CompanionExists(sidecar) Then StagedFileTransfer.CarryFile(sidecar, SidecarPathFor(targetPath), moveFile:=True)
            Catch ex As Exception
                DiagnosticLogService.LogException("Sidecar.AccompanyMove", ex)
                failed.Add(SidecarPathFor(sourcePath))
            End Try
            CarryOtherVersions(sourcePath, targetPath, moveFiles:=True, failed:=failed)
            CarryModelDenoiseFile(sourcePath, targetPath, moveFile:=True, failed:=failed)
            CarryXmpCompanions(sourcePath, targetPath, moveFiles:=True, failed:=failed)
            CarryRrdataFiles(sourcePath, targetPath, moveFiles:=True, failed:=failed)
            CarryDarktableFiles(sourcePath, targetPath, moveFiles:=True, failed:=failed)
            CarryStemFiles(sourcePath, targetPath, moveFiles:=True, failed:=failed)
            Return failed
        End Function

        ''' <summary>Die Begleitdateien eines Bildes, dessen Name sich nur in Gross und Klein geaendert
        ''' hat, auf einem Laufwerk, das beides nicht unterscheidet. Hier wird NUR umbenannt, nie
        ''' kopiert, verglichen oder geloescht. Welche dazugehoeren, sagen dieselben Regeln wie beim
        ''' Verschieben; gesucht wird in der Liste des Ordners, denn File.Exists findet jede
        ''' Schreibweise und verriete die wirkliche nicht. Die Endung behaelt ihre Schreibweise. Was
        ''' sich mehrere Dateien des Stamms teilen, geht erst mit der letzten, die noch den alten
        ''' traegt; bis dahin finden es alle unter beiden.</summary>
        Private Shared Function RenameCompanionsInPlace(sourcePath As String, targetPath As String) As List(Of String)
            Dim failed As New List(Of String)()
            Dim folder = If(Path.GetDirectoryName(sourcePath), "")
            Dim oldName = Path.GetFileName(sourcePath), newName = Path.GetFileName(targetPath)
            Dim oldStem = Path.GetFileNameWithoutExtension(sourcePath), newStem = Path.GetFileNameWithoutExtension(targetPath)
            Dim folderNames As New CaseOnlyRename.FolderNames()
            Try
                Dim files As List(Of String)
                Dim scope = _currentStemScope.Value
                If scope Is Nothing Then
                    files = Directory.EnumerateFiles(folder).ToList()
                Else
                    folderNames = scope.CompanionNames
                    SyncLock scope.TargetListings
                        Dim listing As StemListing = Nothing
                        If Not scope.TargetListings.TryGetValue(folder, listing) OrElse listing.IsStale Then
                            listing = StemListing.Read(folder)
                            scope.TargetListings(folder) = listing
                        End If
                        files = listing.AllFiles()
                    End SyncLock
                End If
                files = files.Where(Function(f) Path.GetFileName(f).StartsWith(oldStem, StringComparison.OrdinalIgnoreCase)).ToList()
                ' Jeder Name so geschrieben, wie er zum alten Bildnamen passt: die Regeln der einzelnen
                ' Begleiter vergleichen ausserhalb von Windows zeichengenau.
                Dim asSource = files.ToDictionary(
                    Function(f) f,
                    Function(f)
                        Dim name = Path.GetFileName(f)
                        Dim prefix = If(name.StartsWith(oldName, StringComparison.OrdinalIgnoreCase), oldName, oldStem)
                        Return Path.Combine(folder, prefix & name.Substring(prefix.Length))
                    End Function, StringComparer.Ordinal)
                Dim appended As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase) From {sourcePath & ".xmp", SidecarPathFor(sourcePath)}
                appended.UnionWith(OtherVersionPaths(sourcePath))
                appended.UnionWith(ModelDenoiseFileService.AllPathsFor(sourcePath))
                appended.UnionWith(RrdataSidecarService.ExistingFor(sourcePath, asSource.Values))
                Dim duplicates As New HashSet(Of String)(DarktableDuplicateService.ExistingFor(sourcePath, asSource.Values), StringComparer.Ordinal)
                Dim stemStays = files.Any(
                    Function(f) Not String.Equals(Path.GetFileName(f), oldName, StringComparison.Ordinal) AndAlso
                                Not String.Equals(Path.GetFileName(f), newName, StringComparison.Ordinal) AndAlso
                                String.Equals(Path.GetFileNameWithoutExtension(f), oldStem, StringComparison.Ordinal) AndAlso
                                Not IsStemCompanion(f))
                For Each companion In files
                    Dim known = asSource(companion)
                    Dim target As String = Nothing
                    If appended.Contains(known) Then
                        target = Path.Combine(folder, newName & Path.GetFileName(known).Substring(oldName.Length))
                    ElseIf duplicates.Contains(known) Then
                        target = DarktableDuplicateService.RenamedFor(known, sourcePath, targetPath)
                    ElseIf Not stemStays AndAlso IsStemCompanion(companion) AndAlso
                           Not String.Equals(Path.GetExtension(companion), Extension, StringComparison.OrdinalIgnoreCase) AndAlso
                           String.Equals(Path.GetFileNameWithoutExtension(known), oldStem, StringComparison.Ordinal) Then
                        target = Path.Combine(folder, newStem & Path.GetExtension(companion))
                    End If
                    If target Is Nothing OrElse String.Equals(companion, target, StringComparison.Ordinal) Then Continue For
                    Try
                        CaseOnlyRename.Rename(companion, target, folderNames)
                        NoteInBatch(companion, added:=False)
                        NoteInBatch(target, added:=True)
                    Catch ex As Exception
                        DiagnosticLogService.LogException("Sidecar.RenameInPlace", ex)
                        failed.Add(companion)
                    End Try
                Next
            Catch ex As Exception
                ' Ordner nicht lesbar: ob Begleiter daliegen, laesst sich nicht sagen, also gemeldet.
                DiagnosticLogService.LogException("Sidecar.RenameInPlace", ex)
                failed.Add(SidecarPathFor(sourcePath))
            End Try
            XmpSidecarService.ForgetFolderListing(folder)
            Return failed
        End Function

        Public Shared Function AccompanyCopy(sourcePath As String, targetPath As String) As List(Of String)
            Dim failed As New List(Of String)()
            CatalogFileBatch.Settle(sourcePath)
            NoteInBatch(targetPath, added:=True)
            Try
                Dim sidecar = SidecarPathFor(sourcePath)
                If CompanionExists(sidecar) Then StagedFileTransfer.CarryFile(sidecar, SidecarPathFor(targetPath), moveFile:=False)
            Catch ex As Exception
                DiagnosticLogService.LogException("Sidecar.AccompanyCopy", ex)
                failed.Add(SidecarPathFor(sourcePath))
            End Try
            CarryOtherVersions(sourcePath, targetPath, moveFiles:=False, failed:=failed)
            CarryModelDenoiseFile(sourcePath, targetPath, moveFile:=False, failed:=failed)
            CarryXmpCompanions(sourcePath, targetPath, moveFiles:=False, failed:=failed)
            CarryRrdataFiles(sourcePath, targetPath, moveFiles:=False, failed:=failed)
            CarryDarktableFiles(sourcePath, targetPath, moveFiles:=False, failed:=failed)
            CarryStemFiles(sourcePath, targetPath, moveFiles:=False, failed:=failed)
            Return failed
        End Function

        ''' <summary>Die ausgelagerten Masken des Referenzprogramms ("foto.acr" neben "foto.cr2"): KI-Masken
        ''' und Pinsel, auf die die XMP nur verweist. Ohne diese Datei zeigen die Verweise ins Leere.</summary>
        Friend Const MaskStoreExtension As String = ".acr"

        ' Fremde Dateien, die wie die Stamm-XMP nur den Stamm des Bildes tragen und mit ihm gehen.
        Private Shared ReadOnly StemFileExtensions As String() = {LivePhotoService.EditListExtension, MaskStoreExtension}

        ''' <summary>Die fremde Datei dieser Endung zu diesem Bild (die Bearbeitungsliste eines Telefons,
        ''' "IMG_0001.AAE" neben "IMG_0001.HEIC", oder <see cref="MaskStoreExtension"/>), in der
        ''' Schreibweise, in der sie daliegt, oder Nothing. Sie traegt den
        ''' Stamm des Bildes und gehoert, wie die Stamm-XMP, allen Dateien dieses Stamms: beim Live
        ''' Photo dem Bild und seinem Film. Im Stapel aus der Liste des Ordners. Ist der Ordner
        ''' nicht lesbar, fliegt die Ausnahme weiter, und der Aufrufer meldet die Datei.</summary>
        Friend Shared Function ExistingStemFile(imagePath As String, extension As String) As String
            If String.IsNullOrWhiteSpace(imagePath) Then Return Nothing
            Dim folder = Path.GetDirectoryName(imagePath)
            Dim stem = Path.GetFileNameWithoutExtension(imagePath)
            If String.IsNullOrEmpty(folder) OrElse String.IsNullOrEmpty(stem) Then Return Nothing
            ' Die Datei selbst hat keine.
            If String.Equals(Path.GetExtension(imagePath), extension, StringComparison.OrdinalIgnoreCase) Then Return Nothing
            Dim sameStem As IEnumerable(Of String)
            Dim scope = _currentStemScope.Value
            If scope Is Nothing Then
                If Not Directory.Exists(folder) Then Return Nothing
                sameStem = Directory.EnumerateFiles(folder, stem & ".*")
            Else
                SyncLock scope.TargetListings
                    Dim listing As StemListing = Nothing
                    If Not scope.TargetListings.TryGetValue(folder, listing) OrElse listing.IsStale Then
                        listing = StemListing.Read(folder)
                        scope.TargetListings(folder) = listing
                    End If
                    sameStem = listing.WithStem(stem)
                End SyncLock
            End If
            Return sameStem.
                Where(Function(candidate) String.Equals(Path.GetFileNameWithoutExtension(candidate), stem, PathIdentity.Comparison) AndAlso
                                          String.Equals(Path.GetExtension(candidate), extension, StringComparison.OrdinalIgnoreCase)).
                OrderBy(Function(candidate) candidate, StringComparer.Ordinal).
                FirstOrDefault()
        End Function

        Private Shared Sub CarryStemFiles(sourcePath As String, targetPath As String, moveFiles As Boolean,
                                          failed As List(Of String))
            For Each stemExtension In StemFileExtensions
                CarryStemFile(sourcePath, targetPath, stemExtension, moveFiles, failed)
            Next
        End Sub

        ''' <summary>Eine fremde Datei aus <see cref="StemFileExtensions"/> geht mit ihrem Bild, nach den
        ''' Regeln der Stamm-XMP: sie kann mehreren Dateien gehoeren (Bild und Film eines Live Photos). Beim
        ''' Verschieben geht sie deshalb erst, wenn keine andere Datei desselben Stamms am alten Ort
        ''' bleibt; solange eine bleibt, bekommt das Ziel eine Kopie. Im Stapel entscheidet erst
        ''' dessen Ende, mit frisch gelesenem Ordner. Eine vorhandene am Ziel wird nie
        ''' ueberschrieben: ist sie bytegleich, ist nichts zu tun, sonst wird die Quelle gemeldet.
        ''' Bewegt wird nur die Datei, gelesen und ausgewertet wird ihr Inhalt nicht.</summary>
        Private Shared Sub CarryStemFile(sourcePath As String, targetPath As String, extension As String,
                                         moveFiles As Boolean, failed As List(Of String))
            Dim source As String
            Try
                source = ExistingStemFile(sourcePath, extension)
            Catch ex As Exception
                ' Ordner nicht lesbar: ob eine daliegt, laesst sich nicht sagen, also gemeldet.
                DiagnosticLogService.LogException("Sidecar.CarryStemFile", ex)
                failed.Add(Path.ChangeExtension(sourcePath, extension))
                Return
            End Try
            If source Is Nothing Then Return
            Try
                Dim target = Path.Combine(If(Path.GetDirectoryName(targetPath), ""),
                                          Path.GetFileNameWithoutExtension(targetPath) & Path.GetExtension(source))
                If String.Equals(source, target, PathIdentity.Comparison) Then Return
                Dim scope = _currentStemScope.Value
                If File.Exists(target) Then
                    If Not File.ReadAllBytes(source).AsSpan().SequenceEqual(File.ReadAllBytes(target)) Then
                        DiagnosticLogService.LogAlways("Sidecar.Accompany",
                            $"Begleitdatei am Ziel vorhanden, nicht ueberschrieben: {Path.GetFileName(target)}")
                        failed.Add(source)
                        Return
                    End If
                    ' Dieselbe Datei liegt schon da: die andere Haelfte des Paars zog vorher um.
                Else
                    StagedFileTransfer.CarryFile(source, target, moveFile:=False)
                    NoteInBatch(target, added:=True)
                End If
                If Not moveFiles Then Return
                If scope IsNot Nothing Then
                    AddPending(scope, New PendingStemRemoval With {.StemXmp = source, .ImagePath = sourcePath, .CopyAt = target})
                ElseIf Not HasStemSibling(sourcePath) Then
                    DeleteExisting(source)
                End If
            Catch ex As Exception
                DiagnosticLogService.LogException("Sidecar.CarryStemFile", ex)
                failed.Add(source)
            End Try
        End Sub

        ''' <summary>Die .rrdata eines anderen Entwicklers geht mit wie die .fpxmp, die des Originals
        ''' und jede virtuelle Kopie (RrdataSidecarService.BelongsTo), unabhaengig davon, ob die
        ''' Einstellung zum Lesen an ist. Ebenso die .rrhistory, der gespeicherte Verlauf eines
        ''' Ablegers. Nur die Datei wird bewegt oder kopiert, ihr Inhalt bleibt
        ''' bytegleich. Eine vorhandene am Ziel wird nie ueberschrieben, sie wird gemeldet.</summary>
        Private Shared Sub CarryRrdataFiles(sourcePath As String, targetPath As String, moveFiles As Boolean,
                                            failed As List(Of String))
            Dim companions As List(Of String)
            Try
                companions = ExistingRrdataFiles(sourcePath)
            Catch ex As Exception
                ' Ordner nicht lesbar: ob eine daliegt, laesst sich nicht sagen, also gemeldet.
                DiagnosticLogService.LogException("Sidecar.CarryRrdata", ex)
                failed.Add(RrdataSidecarService.PathFor(sourcePath))
                Return
            End Try
            For Each companion In companions
                Try
                    Dim target = RrdataSidecarService.RenamedFor(companion, sourcePath, targetPath)
                    StagedFileTransfer.CarryFile(companion, target, moveFiles)
                    If moveFiles Then NoteInBatch(companion, added:=False)
                    NoteInBatch(target, added:=True)
                Catch ex As FileNotFoundException
                    ' Inzwischen von aussen entfernt (die Liste eines Stapels ist bis zu einer
                    ' Sekunde alt): dann gibt es nichts mitzunehmen.
                    NoteInBatch(companion, added:=False)
                Catch ex As Exception
                    DiagnosticLogService.LogException("Sidecar.CarryRrdata", ex)
                    failed.Add(companion)
                End Try
            Next
        End Sub

        ''' <summary>Die .rrdata zu diesem Bild, wie sie daliegen: die des Originals und die virtuellen
        ''' Kopien. Im Stapel aus der Liste des Ordners (StemListing, nach ihrer Gueltigkeit neu
        ''' gelesen), sonst aus einer Aufzaehlung: ein Stapel ueber viele Bilder eines grossen Ordners
        ''' liefe sonst fuer jedes Bild einmal durch den Bestand. Ist der Ordner nicht lesbar, fliegt
        ''' die Ausnahme weiter; die Aufrufer melden die Datei dann, statt sie still zu uebergehen.</summary>
        Friend Shared Function ExistingRrdataFiles(imagePath As String) As List(Of String)
            Dim folder = Path.GetDirectoryName(imagePath)
            If String.IsNullOrEmpty(folder) Then Return New List(Of String)()
            Dim scope = _currentStemScope.Value
            If scope Is Nothing Then
                Return RrdataSidecarService.ExistingFor(imagePath,
                    Directory.EnumerateFiles(folder, RrdataSidecarService.CompanionPattern))
            End If
            SyncLock scope.TargetListings
                Dim listing As StemListing = Nothing
                If Not scope.TargetListings.TryGetValue(folder, listing) OrElse listing.IsStale Then
                    listing = StemListing.Read(folder)
                    scope.TargetListings(folder) = listing
                End If
                Return RrdataSidecarService.ExistingFor(imagePath, listing.RrdataCandidates(Path.GetFileName(imagePath)))
            End SyncLock
        End Function

        ''' <summary>Die Duplikate aus darktable gehen mit wie die virtuellen Kopien der .rrdata: jede
        ''' nummerierte XMP und .dtdata des Bildes und seine .dtdata der Version 0
        ''' (<see cref="DarktableDuplicateService"/>), am neuen Bild unter neuem Stamm mit derselben
        ''' Nummer. Nichts wird ueberschrieben: eine nummerierte XMP am Ziel in jeder Schreibweise
        ''' (<see cref="CarryOne"/>) oder eine .dtdata am Ziel laesst die Quelle stehen und wird
        ''' gemeldet, ausser sie ist bytegleich. Ebenso, wenn am Ziel ein echtes Bild dieses Namens
        ''' liegt ("neu_01.cr2"): die Datei hiesse dort wie seine eigene XMP. Bewegt wird nur die
        ''' Datei, gelesen wird sie nicht.</summary>
        Private Shared Sub CarryDarktableFiles(sourcePath As String, targetPath As String, moveFiles As Boolean,
                                               failed As List(Of String))
            Dim companions As List(Of String)
            Try
                companions = ExistingDarktableFiles(sourcePath)
            Catch ex As Exception
                ' Ordner nicht lesbar: ob eines daliegt, laesst sich nicht sagen, also gemeldet.
                DiagnosticLogService.LogException("Sidecar.CarryDarktable", ex)
                failed.Add(Path.Combine(If(Path.GetDirectoryName(sourcePath), ""),
                                        Path.GetFileNameWithoutExtension(sourcePath) & "_NN" & Path.GetExtension(sourcePath) & ".xmp"))
                Return
            End Try
            For Each companion In companions
                Try
                    Dim target = DarktableDuplicateService.RenamedFor(companion, sourcePath, targetPath)
                    If target Is Nothing Then
                        DiagnosticLogService.LogAlways("Sidecar.Accompany",
                            $"Duplikat nicht mitgenommen, das Ziel hat keine Endung: {Path.GetFileName(companion)}")
                        failed.Add(companion)
                        Continue For
                    End If
                    If String.Equals(companion, target, PathIdentity.Comparison) Then Continue For
                    Dim realTarget = DarktableDuplicateService.RealImageFor(target, targetPath)
                    If realTarget IsNot Nothing AndAlso DarktableDuplicateService.ImageExists(realTarget) Then
                        DiagnosticLogService.LogAlways("Sidecar.Accompany",
                            $"Duplikat nicht mitgenommen, am Ziel liegt das Bild {Path.GetFileName(realTarget)}")
                        failed.Add(companion)
                        Continue For
                    End If
                    If companion.EndsWith(".xmp", StringComparison.OrdinalIgnoreCase) Then
                        ' Meldet selbst, was nicht mitkam.
                        CarryOne(companion, target, moveFiles, removeSourceIfSame:=moveFiles, failed:=failed)
                    Else
                        CarryDataFile(companion, target, moveFiles, failed)
                    End If
                    If moveFiles AndAlso Not File.Exists(companion) Then NoteInBatch(companion, added:=False)
                    If File.Exists(target) Then NoteInBatch(target, added:=True)
                Catch ex As FileNotFoundException
                    ' Inzwischen von aussen entfernt: dann gibt es nichts mitzunehmen.
                    NoteInBatch(companion, added:=False)
                Catch ex As Exception
                    DiagnosticLogService.LogException("Sidecar.CarryDarktable", ex)
                    failed.Add(companion)
                End Try
            Next
        End Sub

        ''' <summary>Eine .dtdata ans Ziel. Liegt dort schon eine, bleibt sie: ist sie bytegleich,
        ''' ist nichts zu tun (beim Verschieben geht die Quelle), sonst wird die Quelle gemeldet.
        ''' Andere Fehler fliegen weiter.</summary>
        Private Shared Sub CarryDataFile(source As String, target As String, moveFile As Boolean, failed As List(Of String))
            If CompanionExists(target) Then
                If Not File.ReadAllBytes(source).AsSpan().SequenceEqual(File.ReadAllBytes(target)) Then
                    DiagnosticLogService.LogAlways("Sidecar.Accompany",
                        $"Begleitdatei am Ziel vorhanden, nicht ueberschrieben: {Path.GetFileName(target)}")
                    failed.Add(source)
                    Return
                End If
                If moveFile Then File.Delete(source)
                Return
            End If
            StagedFileTransfer.CarryFile(source, target, moveFile)
        End Sub

        ''' <summary>Die Beistelldateien der Duplikate aus darktable zu diesem Bild, wie sie daliegen
        ''' (<see cref="DarktableDuplicateService.ExistingFor"/>). Im Stapel aus der Liste des Ordners,
        ''' sonst aus einer Aufzaehlung der Dateien, die mit dem Stamm beginnen. Ist der Ordner nicht
        ''' lesbar, fliegt die Ausnahme weiter; die Aufrufer melden die Datei dann.</summary>
        Friend Shared Function ExistingDarktableFiles(imagePath As String) As List(Of String)
            Dim folder = Path.GetDirectoryName(imagePath)
            Dim stem = Path.GetFileNameWithoutExtension(imagePath)
            If String.IsNullOrEmpty(folder) OrElse String.IsNullOrEmpty(stem) Then Return New List(Of String)()
            Dim scope = _currentStemScope.Value
            If scope Is Nothing Then
                Return DarktableDuplicateService.ExistingFor(imagePath, Directory.EnumerateFiles(folder, stem & "*"))
            End If
            SyncLock scope.TargetListings
                Dim listing As StemListing = Nothing
                If Not scope.TargetListings.TryGetValue(folder, listing) OrElse listing.IsStale Then
                    listing = StemListing.Read(folder)
                    scope.TargetListings(folder) = listing
                End If
                ' Nachgeschlagen statt durchgegangen: je Bild nur die Dateien, die nach dem Namen in
                ' Frage kommen, und die Frage nach dem echten Bild ueber den Stamm.
                Dim folderListing = listing
                Return DarktableDuplicateService.ExistingAmong(imagePath, folderListing.DarktableCandidates(stem),
                                                               Function(realImage) folderListing.HasImageNamed(realImage))
            End SyncLock
        End Function

        ''' <summary>Die aufgehobenen fremden Fassungen der .fpxmp (".fpxmp.other" bis ".other4",
        ''' <see cref="PreserveOtherVersion"/>) gehen mit wie die .fpxmp, jede unter ihrem Namen
        ''' am neuen Bild. Eine vorhandene am Ziel wird nie ueberschrieben, sie wird gemeldet.</summary>
        Private Shared Sub CarryOtherVersions(sourcePath As String, targetPath As String, moveFiles As Boolean,
                                              failed As List(Of String))
            Dim sources = OtherVersionPaths(sourcePath)
            Dim targets = OtherVersionPaths(targetPath)
            For index = 0 To sources.Count - 1
                Try
                    If Not CompanionExists(sources(index)) Then Continue For
                    StagedFileTransfer.CarryFile(sources(index), targets(index), moveFiles)
                Catch ex As Exception
                    DiagnosticLogService.LogException("Sidecar.CarryOther", ex)
                    failed.Add(sources(index))
                End Try
            Next
        End Sub

        ''' <summary>Die .fpdnz (ModelDenoiseFileService) geht mit wie die .fpxmp. Ihr Schluessel
        ''' kennt den Pfad nicht, nur Groesse und Aenderungszeit der RAW; behaelt die Kopie die
        ''' Aenderungszeit nicht, passt sie eben nicht mehr und das Modell rechnet. Eine vorhandene
        ''' am Ziel wird nie ueberschrieben.</summary>
        Private Shared Sub CarryModelDenoiseFile(sourcePath As String, targetPath As String, moveFile As Boolean,
                                                 failed As List(Of String))
            ' Je Verfahren eine.
            Dim sources = ModelDenoiseFileService.AllPathsFor(sourcePath), targets = ModelDenoiseFileService.AllPathsFor(targetPath)
            For index = 0 To sources.Count - 1
                Try
                    If Not CompanionExists(sources(index)) Then Continue For
                    ' Ueber eine Teildatei: eine abgebrochene Kopie (die .fpdnz ist gross) liegt nie halb
                    ' unter dem Endnamen.
                    StagedFileTransfer.CarryFile(sources(index), targets(index), moveFile)
                Catch ex As Exception
                    DiagnosticLogService.LogException("Sidecar.CarryModelDenoise", ex)
                    failed.Add(sources(index))
                End Try
            Next
        End Sub

        ''' <summary>Beim Papierkorb wandern die Begleitdateien ebenfalls in den Papierkorb (die
        ''' Bilddatei laesst sich so mitsamt Rezept wiederherstellen), sonst werden sie geloescht. Die
        ''' ersetzte XMP-Form nur, wenn keine andere Datei desselben Stamms mehr da ist. Liefert die
        ''' Pfade der Begleiter, die nicht entfernt werden konnten.</summary>
        Public Shared Function AccompanyDelete(rawPath As String, useTrash As Boolean) As List(Of String)
            Return AccompanyDeleteCore(rawPath, useTrash, AddressOf TrashService.MoveToTrash)
        End Function

        Private Shared Function AccompanyDeleteCore(rawPath As String, useTrash As Boolean,
                                                    moveToTrash As Func(Of String, Boolean)) As List(Of String)
            Dim failed As New List(Of String)()
            NoteInBatch(rawPath, added:=False)
            Dim companions As New List(Of String) From {SidecarPathFor(rawPath), rawPath & ".xmp"}
            companions.AddRange(ModelDenoiseFileService.AllPathsFor(rawPath))
            ' Die aufgehobenen fremden Fassungen der .fpxmp gehoeren ebenso zum Bild.
            companions.AddRange(OtherVersionPaths(rawPath))
            Dim stemXmp = StemXmpPathFor(rawPath)
            ' Erst nachsehen, ob es die Stamm-XMP gibt: HasStemSibling zaehlt den Ordner auf. Ist sie
            ' nicht erreichbar, wird sie gemeldet statt still uebergangen (CompanionExists).
            Dim stemExists As Boolean
            Try
                ' In der Schreibweise, in der sie daliegt ("foto.XMP"): unter diesem Namen fuehren
                ' sie der Stapel und seine Ordnerliste.
                Dim actualStem = If(stemXmp Is Nothing, Nothing, ExistingCompanion(stemXmp))
                stemExists = actualStem IsNot Nothing
                If stemExists Then stemXmp = actualStem
            Catch ex As Exception
                DiagnosticLogService.LogException("Sidecar.AccompanyDelete", ex)
                failed.Add(stemXmp)
                stemExists = False
            End Try
            If stemExists Then
                Dim scope = _currentStemScope.Value
                If scope IsNot Nothing Then
                    ' Im Stapel entscheidet erst dessen Ende, mit frisch gelesenem Ordner.
                    AddPending(scope, New PendingStemRemoval With {
                        .StemXmp = stemXmp, .ImagePath = rawPath, .UseTrash = useTrash, .MoveToTrash = moveToTrash})
                ElseIf Not HasStemSibling(rawPath) Then
                    companions.Add(stemXmp)
                End If
            End If
            ' Die .rrdata eines anderen Entwicklers samt virtuellen Kopien, wie die .xmp in den
            ' Papierkorb oder weg. Ordner nicht lesbar: gemeldet, nicht still uebergangen.
            Try
                companions.AddRange(ExistingRrdataFiles(rawPath))
            Catch ex As Exception
                DiagnosticLogService.LogException("Sidecar.AccompanyDelete", ex)
                failed.Add(RrdataSidecarService.PathFor(rawPath))
            End Try
            ' Die Duplikate aus darktable samt .dtdata: ohne das Bild nutzlos, darktable selbst raeumt
            ' sie beim Loeschen des Bildes ebenso mit weg. Wie die .xmp in den Papierkorb oder weg.
            Try
                companions.AddRange(ExistingDarktableFiles(rawPath))
            Catch ex As Exception
                DiagnosticLogService.LogException("Sidecar.AccompanyDelete", ex)
                failed.Add(Path.Combine(If(Path.GetDirectoryName(rawPath), ""),
                                        Path.GetFileNameWithoutExtension(rawPath) & "_NN" & Path.GetExtension(rawPath) & ".xmp"))
            End Try
            ' Die Bearbeitungsliste eines Telefons und die ausgelagerten Masken, nach der Regel der
            ' Stamm-XMP: sie gehen erst mit der letzten Datei ihres Stamms (beim Live Photo mit Bild
            ' UND Film).
            For Each stemExtension In StemFileExtensions
                Try
                    Dim stemFile = ExistingStemFile(rawPath, stemExtension)
                    If stemFile Is Nothing Then Continue For
                    Dim scope = _currentStemScope.Value
                    If scope IsNot Nothing Then
                        AddPending(scope, New PendingStemRemoval With {
                            .StemXmp = stemFile, .ImagePath = rawPath, .UseTrash = useTrash, .MoveToTrash = moveToTrash})
                    ElseIf Not HasStemSibling(rawPath) Then
                        companions.Add(stemFile)
                    End If
                Catch ex As Exception
                    DiagnosticLogService.LogException("Sidecar.AccompanyDelete", ex)
                    failed.Add(Path.ChangeExtension(rawPath, stemExtension))
                End Try
            Next
            For Each listed In companions
                Dim companion = listed
                Try
                    companion = ExistingCompanion(listed)
                    If companion Is Nothing Then Continue For
                    If useTrash Then
                        If Not moveToTrash(companion) Then Throw New IOException("Papierkorb nicht verfuegbar: " & companion)
                    Else
                        File.Delete(companion)
                    End If
                Catch ex As Exception
                    DiagnosticLogService.LogException("Sidecar.AccompanyDelete", ex)
                    failed.Add(companion)
                End Try
            Next
            Return failed
        End Function

        ''' <summary>Liegt dort eine Begleitdatei? False NUR, wenn sie fehlt (Datei oder Ordner nicht
        ''' gefunden), und fuer einen Ordner dieses Namens. Jeder andere Fehler (Freigabe weg, keine
        ''' Rechte) fliegt als Ausnahme weiter: File.Exists sagte dann ebenfalls "fehlt", und die
        ''' Begleitdatei blieb nach dem Loeschen oder Verschieben des Bildes still am alten Ort
        ''' liegen. Die Aufrufer melden sie dann.</summary>
        Private Shared Function CompanionExists(filePath As String) As Boolean
            Try
                Return (File.GetAttributes(filePath) And FileAttributes.Directory) = 0
            Catch ex As FileNotFoundException
                Return False
            Catch ex As DirectoryNotFoundException
                Return False
            End Try
        End Function

        ''' <summary>Die Begleitdatei unter diesem Namen, wie sie auf der Platte liegt, oder Nothing.
        ''' Eine XMP auch mit anders geschriebener Endung ("foto.cr2.XMP", siehe
        ''' <see cref="XmpSidecarService.ExistingXmpPath"/>); die eigenen Begleiter (.fpxmp, .fpdnz)
        ''' schreibt nur diese Anwendung, und zwar klein. Fehler wie bei
        ''' <see cref="CompanionExists"/>.</summary>
        Private Shared Function ExistingCompanion(filePath As String) As String
            If filePath.EndsWith(".xmp", StringComparison.OrdinalIgnoreCase) Then
                Return XmpSidecarService.ExistingXmpPath(filePath, strict:=True)
            End If
            Return If(CompanionExists(filePath), filePath, Nothing)
        End Function

        ''' <summary>Der Zielname einer XMP mit der Endung in der Schreibweise der Quelle: aus
        ''' "foto.cr2.XMP" wird "neu.cr2.XMP" und nicht "neu.cr2.xmp". Das Programm, das sie angelegt
        ''' hat, sucht sie so.</summary>
        Private Shared Function WithXmpSuffixOf(target As String, actualSource As String) As String
            Return target.Substring(0, target.Length - 4) & actualSource.Substring(actualSource.Length - 4)
        End Function

        ''' <summary>Nimmt die fremden XMP-Dateien mit. Siehe den Block oben fuer die Regeln.</summary>
        Private Shared Sub CarryXmpCompanions(sourcePath As String, targetPath As String, moveFiles As Boolean,
                                              failed As List(Of String))
            ' Angehaengte Form: gehoert eindeutig dieser einen Datei.
            CarryOne(sourcePath & ".xmp", targetPath & ".xmp", moveFiles, removeSourceIfSame:=moveFiles, failed:=failed)
            ' Ersetzte Form: geteilt moeglich.
            Dim sourceStem = StemXmpPathFor(sourcePath)
            Dim targetStem = StemXmpPathFor(targetPath)
            If sourceStem Is Nothing OrElse targetStem Is Nothing Then Return
            If String.Equals(sourceStem, targetStem, PathIdentity.Comparison) Then Return
            ' Ohne Stamm-XMP gibt es nichts mitzunehmen, und die Aufzaehlung des Ordners in
            ' HasStemSibling entfaellt (siehe AccompanyDeleteCore). Nicht erreichbar heisst nicht
            ' "fehlt": dann wird sie gemeldet.
            Try
                Dim actualStem = ExistingCompanion(sourceStem)
                If actualStem Is Nothing Then Return
                sourceStem = actualStem
            Catch ex As Exception
                DiagnosticLogService.LogException("Sidecar.AccompanyXmp", ex)
                failed.Add(sourceStem)
                Return
            End Try
            targetStem = WithXmpSuffixOf(targetStem, sourceStem)
            ' Die ersetzte Form am Ziel kann einem anderen Bild gehoeren: weil dort schon eine liegt
            ' (in welcher Schreibweise auch immer), oder weil dort ein anderes Bild desselben Stamms
            ' liegt (foto.jpg neben dem neuen foto.cr2), das eine neue foto.xmp sonst ebenso faende
            ' und fremde Bewertungen und Stichwoerter uebernaehme. Der eindeutige Name nimmt die
            ' Quell-XMP dann auf und hat beim Lesen Vorrang. Im Zweifel (Ordner nicht lesbar) der
            ' eindeutige Name.
            Dim stemTaken = XmpSidecarService.ExistingXmpPath(targetStem, strict:=False) IsNot Nothing
            Dim targetHasSibling = Not stemTaken AndAlso HasStemSiblingInBatch(targetPath, whenUnknown:=True)
            If (stemTaken OrElse targetHasSibling) AndAlso
               XmpSidecarService.ExistingXmpPath(targetPath & ".xmp", strict:=False) Is Nothing Then
                targetStem = WithXmpSuffixOf(targetPath & ".xmp", sourceStem)
            ElseIf targetHasSibling Then
                ' Der eindeutige Name ist schon belegt (die angehaengte Form kam eben mit), die
                ' Stamm-Form wuerde dem Nachbarn zugeordnet: kein freier Platz, die Quell-XMP bleibt
                ' und wird gemeldet, wie bei einer fremden XMP am Ziel.
                DiagnosticLogService.LogAlways("Sidecar.Accompany",
                    $"Stamm-XMP nicht mitgenommen, am Ziel liegt ein Bild desselben Stamms: {Path.GetFileName(targetStem)}")
                failed.Add(sourceStem)
                Return
            End If
            Dim scope = _currentStemScope.Value
            If moveFiles AndAlso scope IsNot Nothing Then
                ' Im Stapel nur kopieren und vormerken: ob die Quelle gehen darf, entscheidet das Ende
                ' mit frisch gelesenem Ordner. Liegt dieselbe Datei schon am Ziel (das Geschwister
                ' zog im selben Stapel vorher um), ist das kein Fehler.
                CarryOne(sourceStem, targetStem, moveFile:=False, removeSourceIfSame:=False, failed:=failed, sameIsDone:=True)
                AddPending(scope, New PendingStemRemoval With {.StemXmp = sourceStem, .ImagePath = sourcePath, .CopyAt = targetStem})
                Return
            End If
            ' Beim Kopieren bleibt die Quell-XMP ohnehin, ob ein Geschwister da ist oder nicht.
            Dim siblingStays = moveFiles AndAlso HasStemSibling(sourcePath)
            CarryOne(sourceStem, targetStem, moveFiles AndAlso Not siblingStays,
                     removeSourceIfSame:=moveFiles AndAlso Not siblingStays, failed:=failed)
        End Sub

        Private Shared Sub CarryOne(source As String, target As String, moveFile As Boolean, removeSourceIfSame As Boolean,
                                    failed As List(Of String), Optional sameIsDone As Boolean = False)
            Try
                ' Die Quelle in ihrer Schreibweise, und das Ziel bekommt deren Endung. Eine XMP am Ziel
                ' zaehlt in jeder Schreibweise als vorhanden: daneben eine zweite anzulegen hiesse,
                ' dass zwei Dateien dasselbe Bild beschreiben und je nach Programm die eine oder die
                ' andere gilt.
                Dim actualSource = ExistingCompanion(source)
                If actualSource Is Nothing Then Return
                source = actualSource
                target = WithXmpSuffixOf(target, source)
                Dim existingTarget = XmpSidecarService.ExistingXmpPath(target, strict:=False)
                ' Die Quelle selbst ist kein belegtes Ziel.
                If existingTarget IsNot Nothing AndAlso String.Equals(existingTarget, source, PathIdentity.Comparison) Then existingTarget = Nothing
                If existingTarget IsNot Nothing Then
                    target = existingTarget
                    ' Liegt dort schon DIESELBE Datei (ein Stapel, der foto.cr2 und foto.jpg nacheinander
                    ' umbenennt, hat sie beim ersten Schritt kopiert), bleibt die Quelle sonst als Waise
                    ' zurueck. Eine ANDERE Datei am Ziel gehoert jemand anderem und bleibt.
                    Dim same = (removeSourceIfSame OrElse sameIsDone) AndAlso
                               File.ReadAllBytes(source).AsSpan().SequenceEqual(File.ReadAllBytes(target))
                    If same AndAlso removeSourceIfSame Then
                        File.Delete(source)
                    ElseIf same Then
                        ' Schon da, nichts zu tun.
                    Else
                        DiagnosticLogService.LogAlways("Sidecar.Accompany",
                            $"XMP am Ziel vorhanden, nicht ueberschrieben: {Path.GetFileName(target)}")
                        failed.Add(source)
                    End If
                    Return
                End If
                StagedFileTransfer.CarryFile(source, target, moveFile)
                XmpSidecarService.ForgetFolderListing(Path.GetDirectoryName(target))
            Catch ex As Exception
                DiagnosticLogService.LogException("Sidecar.AccompanyXmp", ex)
                failed.Add(source)
            End Try
        End Sub

        ''' <summary>Ein verwaister Begleiter darf nicht ersetzt und eine fremde Stamm-XMP nicht
        ''' an ein Bild ohne eigene XMP angehaengt werden. Liefert den kollidierenden Pfad.
        '''
        ''' <paramref name="replacingTarget"/>: das vorhandene Ziel ist zum Ersetzen freigegeben. Dann
        ''' gehoert seine Stamm-XMP ("ziel/foto.xmp" neben "ziel/foto.cr2") ihm und geht mit ihm
        ''' beiseite (<see cref="OwnedStemXmp"/>), statt den Vorgang aufzuhalten - es sei denn, ein
        ''' anderes Bild desselben Stamms liegt dort und kann sie ebenso meinen.</summary>
        Public Shared Function UnrelatedTargetSidecar(sourcePath As String, targetPath As String,
                                                      Optional replacingTarget As Boolean = False) As String
            If Not File.Exists(targetPath) AndAlso File.Exists(SidecarPathFor(targetPath)) Then Return SidecarPathFor(targetPath)
            ' Ebenso eine verwaiste .rrdata eines anderen Entwicklers: das Bild bekaeme sonst ihre
            ' Angaben, und die eigene bliebe am alten Ort.
            If Not File.Exists(targetPath) AndAlso Not String.Equals(sourcePath, targetPath, PathIdentity.Comparison) AndAlso
               File.Exists(RrdataSidecarService.PathFor(targetPath)) Then Return RrdataSidecarService.PathFor(targetPath)
            ' Die XMP in jeder Schreibweise der Endung (XmpSidecarService.ExistingXmpPath).
            If Not File.Exists(targetPath) AndAlso Not String.Equals(sourcePath, targetPath, PathIdentity.Comparison) Then
                Dim targetAppended = XmpSidecarService.ExistingXmpPath(targetPath & ".xmp", strict:=False)
                If targetAppended IsNot Nothing Then Return targetAppended
                ' Ebenso ein verwaistes Duplikat aus darktable ("neu_01.cr2.xmp" ohne "neu.cr2"):
                ' darktable hielte es danach fuer ein Duplikat des neuen Bildes. Was der Quelle selbst
                ' gehoert (ein Umbenennen nur der Schreibweise), geht ohnehin mit und zaehlt nicht.
                Try
                    Dim targetFolder = Path.GetDirectoryName(targetPath)
                    Dim orphan = If(String.IsNullOrEmpty(targetFolder) OrElse Not Directory.Exists(targetFolder), Nothing,
                                    ExistingDarktableFiles(targetPath).
                                        FirstOrDefault(Function(f) DarktableDuplicateService.VersionPart(f, sourcePath) Is Nothing))
                    If orphan IsNot Nothing Then Return orphan
                Catch ex As Exception
                    ' Zielordner nicht lesbar: dann scheitert der Vorgang ohnehin am Ziel selbst.
                    DiagnosticLogService.LogException("Sidecar.UnrelatedTargetSidecar", ex)
                End Try
            End If
            Dim sourceStem = StemXmpPathFor(sourcePath)
            Dim targetStem = StemXmpPathFor(targetPath)
            If targetStem Is Nothing Then Return Nothing
            If String.Equals(sourceStem, targetStem, PathIdentity.Comparison) Then Return Nothing
            Dim existingTargetStem = XmpSidecarService.ExistingXmpPath(targetStem, strict:=False)
            If existingTargetStem Is Nothing Then Return Nothing
            If replacingTarget AndAlso File.Exists(targetPath) AndAlso OwnedStemXmp(targetPath) IsNot Nothing Then Return Nothing
            If XmpSidecarService.ExistingXmpPath(sourcePath & ".xmp", strict:=False) Is Nothing AndAlso
               (sourceStem Is Nothing OrElse XmpSidecarService.ExistingXmpPath(sourceStem, strict:=False) Is Nothing) Then Return existingTargetStem
            Return Nothing
        End Function

        ''' <summary>Die Stamm-XMP ("ordner/foto.xmp"), wenn sie vorhanden ist und allein dieser Datei
        ''' gehoert, weil kein anderes Bild desselben Stamms daneben liegt. Sonst Nothing: dann kann
        ''' sie ebenso einem Nachbarn gehoeren (foto.jpg neben foto.cr2) und wird nicht angefasst.
        '''
        ''' Im Stapel wird der Ordner dafuer nur einmal gelesen: beim Ersetzen vieler Bilder lief
        ''' sonst fuer jedes eine Aufzaehlung des Zielordners. Sagt die gemerkte Liste faelschlich
        ''' "allein", geht die XMP beiseite, und ihr Loeschen entscheidet erst das Ende des Stapels mit
        ''' frisch gelesenem Ordner (<see cref="DeferAsideStemRemoval"/>); verloren geht nichts.</summary>
        Public Shared Function OwnedStemXmp(imagePath As String) As String
            ' In der Schreibweise, in der sie daliegt (auch "foto.XMP").
            Dim stem = XmpSidecarService.ExistingXmpPath(StemXmpPathFor(imagePath), strict:=False)
            If stem Is Nothing Then Return Nothing
            ' Im Zweifel geteilt: dann bleibt sie, wo sie ist.
            If HasStemSiblingInBatch(imagePath, whenUnknown:=True) Then Return Nothing
            Return stem
        End Function

        ''' <summary>Was nach der Regel von <see cref="OwnedStemXmp"/> allein dieser Datei gehoert: die
        ''' Stamm-XMP und die Dateien aus <see cref="StemFileExtensions"/>. Blieben diese beim Ersetzen
        ''' liegen, stuenden die Masken des alten Bildes neben dem neuen.</summary>
        Public Shared Function OwnedStemFiles(imagePath As String) As List(Of String)
            Dim result As New List(Of String)()
            Dim stemXmp = OwnedStemXmp(imagePath)
            If stemXmp IsNot Nothing Then result.Add(stemXmp)
            Try
                Dim others = StemFileExtensions.Select(Function(stemExtension) ExistingStemFile(imagePath, stemExtension)).
                    Where(Function(stemFile) stemFile IsNot Nothing).ToList()
                If others.Count > 0 AndAlso Not HasStemSiblingInBatch(imagePath, whenUnknown:=True) Then result.AddRange(others)
            Catch ex As Exception
                DiagnosticLogService.LogException("Sidecar.OwnedStemFiles", ex)
            End Try
            Return result
        End Function

        ''' <summary>HasStemSibling, im Stapel aus der Liste des Ordners (StemListing, nach ihrer
        ''' Gueltigkeit neu gelesen) statt mit einer Aufzaehlung je Bild. Laesst sich der Ordner nicht
        ''' lesen, gilt <paramref name="whenUnknown"/>: der Aufrufer waehlt die sichere Seite.</summary>
        Private Shared Function HasStemSiblingInBatch(imagePath As String, whenUnknown As Boolean) As Boolean
            Dim scope = _currentStemScope.Value
            If scope Is Nothing Then Return HasStemSibling(imagePath)
            Dim folder = Path.GetDirectoryName(imagePath)
            If String.IsNullOrEmpty(folder) Then Return whenUnknown
            Dim sameStem As List(Of String)
            Try
                SyncLock scope.TargetListings
                    Dim listing As StemListing = Nothing
                    If Not scope.TargetListings.TryGetValue(folder, listing) OrElse listing.IsStale Then
                        listing = StemListing.Read(folder)
                        scope.TargetListings(folder) = listing
                    End If
                    sameStem = listing.WithStem(Path.GetFileNameWithoutExtension(imagePath))
                End SyncLock
            Catch ex As Exception
                DiagnosticLogService.LogException("Sidecar.HasStemSiblingInBatch", ex)
                Return whenUnknown
            End Try
            Return HasStemSiblingAmong(sameStem, imagePath)
        End Function

        ''' <summary>Nach einem gelungenen Ersetzen: die mit dem alten Ziel beiseitegelegte Stamm-XMP
        ''' nicht sofort loeschen, sondern am Ende des Stapels mit frisch gelesenem Ordner. Hat das Bild
        ''' am Ziel dann doch ein Geschwister, gehoerte die XMP auch ihm und kommt an ihren Namen
        ''' zurueck. True, wenn vorgemerkt (im Stapel); False ausserhalb, dann loescht der Aufrufer.</summary>
        Public Shared Function DeferAsideStemRemoval(asideStem As String, originalStem As String, imagePath As String) As Boolean
            Dim scope = _currentStemScope.Value
            If scope Is Nothing Then Return False
            AddPending(scope, New PendingStemRemoval With {.StemXmp = asideStem, .AsideOriginal = originalStem, .ImagePath = imagePath})
            Return True
        End Function

        ''' <summary>"ordner/foto.cr2" -> "ordner/foto.xmp"; Nothing, wenn die Datei selbst eine .xmp
        ''' ist oder keine Endung hat (dann gibt es keine ersetzte Form).</summary>
        Friend Shared Function StemXmpPathFor(imagePath As String) As String
            If String.IsNullOrWhiteSpace(imagePath) Then Return Nothing
            Dim ext = Path.GetExtension(imagePath)
            If String.IsNullOrEmpty(ext) OrElse String.Equals(ext, ".xmp", StringComparison.OrdinalIgnoreCase) Then Return Nothing
            Return Path.ChangeExtension(imagePath, ".xmp")
        End Function

        ' ── Stamm-XMP im Stapel ──────────────────────────────────────────────────
        ' HasStemSibling zaehlt den Ordner auf, und unter Unix liest die Aufzaehlung dafuer ALLE
        ' Eintraege, das Namensmuster filtert erst danach. Ein Stapel ueber viele Bilder mit
        ' Stamm-XMP in einem grossen Ordner lief so fuer jedes Bild einmal durch den Bestand, auf der
        ' Netzfreigabe quadratisch langsam.
        '
        ' Eine gemerkte Ordnerliste waere schnell, aber falsch in der gefaehrlichen Richtung: kommt
        ' waehrenddessen von aussen foto.jpg neben foto.cr2 und foto.xmp, saehe sie das Geschwister
        ' nicht, und die geteilte XMP wuerde verschoben oder geloescht. Innerhalb eines Stapels
        ' (BatchScope) wird deshalb gar nicht mehr nach Geschwistern gefragt: die Stamm-XMP wird
        ' beim Verschieben nur KOPIERT, beim Loeschen stehen gelassen, und beides vorgemerkt. Erst am
        ' Ende des Stapels liest Finish jeden betroffenen Ordner EINMAL frisch und entfernt, was dann
        ' wirklich kein Geschwister mehr hat. Eine Fehlentscheidung kostet so hoechstens eine Kopie zu
        ' viel, nie eine verlorene XMP. Ausserhalb eines Stapels wird wie bisher sofort gefragt.

        Friend NotInheritable Class PendingStemRemoval
            ''' Die Stamm-XMP am alten Ort.
            Friend StemXmp As String
            ''' Das Bild, das umgezogen oder geloescht ist; es zaehlt nicht als Geschwister.
            Friend ImagePath As String
            ''' Beim Verschieben die Kopie am Ziel. Entfernt wird nur, wenn sie bytegleich da ist.
            Friend CopyAt As String
            ''' Beim Loeschen: in den Papierkorb statt endgueltig.
            Friend UseTrash As Boolean
            Friend MoveToTrash As Func(Of String, Boolean)
            ''' Beim Ersetzen eines Ziels: der urspruengliche Name der beiseitegelegten Stamm-XMP
            ''' (StemXmp ist dann die beiseitegelegte Datei, ImagePath das neue Bild am Ziel).
            Friend AsideOriginal As String
        End Class

        ''' <summary>Ein laufender Stapel (<see cref="BatchScope"/>). <see cref="Finish"/> entscheidet
        ''' ueber die vorgemerkten Stamm-XMP und liefert, was sich nicht entfernen liess; der Aufrufer
        ''' ruft es am Ende der Schleife IM HINTERGRUND und meldet das Ergebnis. Dispose beendet den
        ''' Rahmen und holt Finish nur nach, wenn es nicht gerufen wurde (etwa nach einer Ausnahme);
        ''' dann bleibt es beim Protokoll.</summary>
        Public NotInheritable Class SidecarBatch
            Implements IDisposable

            Friend ReadOnly Pending As New List(Of PendingStemRemoval)()
            ''' Zielordner, gelesen und nach Stamm geordnet, fuer OwnedStemXmp; nach
            ''' StemListing.MaxAgeSeconds neu gelesen.
            Friend ReadOnly TargetListings As New Dictionary(Of String, StemListing)(PathIdentity.Comparer)
            ''' Die Namen der Ordner fuer Begleiter, die nur ihre Schreibweise aendern (RenameCompanionsInPlace).
            Friend ReadOnly CompanionNames As New CaseOnlyRename.FolderNames()
            Private ReadOnly _previous As SidecarBatch
            Private _finished As Boolean
            Private _disposed As Boolean

            Friend Sub New(previous As SidecarBatch)
                _previous = previous
            End Sub

            ''' <summary>Entfernt die vorgemerkten Stamm-XMP, die kein Geschwister mehr haben, und
            ''' liefert die Pfade derer, bei denen das scheiterte. Ein zweiter Aufruf tut nichts.
            ''' Liest Ordner und Dateien: nicht auf dem Anzeigefaden rufen.</summary>
            Public Function Finish() As List(Of String)
                Dim toFinish As List(Of PendingStemRemoval)
                SyncLock Pending
                    If _finished Then Return New List(Of String)()
                    _finished = True
                    toFinish = Pending.ToList()
                    Pending.Clear()
                End SyncLock
                Return FinishPendingStemRemovals(toFinish)
            End Function

            ''' <summary>Beendet den Rahmen. Wurde Finish nicht gerufen, laeuft es hier im Hintergrund
            ''' nach, nie auf dem Faden des Aufrufers (das kann der Anzeigefaden sein); was dann
            ''' scheitert, steht nur im Protokoll. Die Aufrufer rufen Finish deshalb auch nach einer
            ''' Ausnahme selbst.</summary>
            Public Sub Dispose() Implements IDisposable.Dispose
                If _disposed Then Return
                _disposed = True
                _currentStemScope.Value = _previous
                Dim open As Boolean
                SyncLock Pending
                    open = Not _finished
                End SyncLock
                If Not open Then Return
                Task.Run(Sub()
                             Dim failed = Finish()
                             If failed.Count > 0 Then
                                 DiagnosticLogService.LogAlways("Sidecar.FinishStemXmp", "nicht entfernt: " & String.Join(", ", failed))
                             End If
                         End Sub)
            End Sub
        End Class

        ''' <summary>Ein Ordner, nach Stamm geordnet, mit dem Zeitpunkt des Lesens. Aelter als
        ''' <see cref="MaxAgeSeconds"/> wird er neu gelesen: so sieht eine Entscheidung, was von aussen
        ''' dazukam, spaetestens nach dieser Zeit, und ein grosser Ordner wird trotzdem hoechstens
        ''' einmal je Zeitspanne gelesen statt je Bild.</summary>
        Friend NotInheritable Class StemListing
            Friend Const MaxAgeSeconds As Double = 1.0
            ''' Stamm -> Pfade mit diesem Stamm.
            Private ReadOnly _byStem As New Dictionary(Of String, List(Of String))(PathIdentity.Comparer)
            ''' Alle Dateien des Ordners, fuer die Frage, ob eine bestimmte da ist.
            Private ReadOnly _all As New HashSet(Of String)(PathIdentity.Comparer)
            ''' Stamm eines Bildes -> nummerierte XMP und .dtdata, die nach dem Namen zu ihm gehoeren
            ''' koennen (DarktableDuplicateService.ImageStemsFor). Ohne diese Ordnung ging ein Stapel
            ''' fuer jedes Bild den ganzen Ordner durch; bei Tausenden Dateien dauerte er Minuten.
            Private ReadOnly _darktableByStem As New Dictionary(Of String, List(Of String))(PathIdentity.Comparer)
            ''' Bildname -> .rrdata und .rrhistory, die nach dem Namen zu ihm gehoeren koennen
            ''' (RrdataSidecarService.ImageNamesFor), aus demselben Grund.
            Private ReadOnly _rrdataByImageName As New Dictionary(Of String, List(Of String))(PathIdentity.Comparer)
            ''' Beginn des Lesens: was danach von AUSSEN entstand, kennt die Liste nicht. Was der
            ''' eigene Stapel anlegt oder wegnimmt, traegt er nach (Add, Remove).
            Friend ReadUtc As DateTime
            Friend ReadSeconds As Double

            Friend Function Contains(filePath As String) As Boolean
                Return _all.Contains(filePath)
            End Function

            ''' <summary>Alle Dateien des Ordners, als Kopie.</summary>
            Friend Function AllFiles() As List(Of String)
                Return _all.ToList()
            End Function

            ''' <summary>Die Pfade mit diesem Stamm, als Kopie.</summary>
            Friend Function WithStem(stem As String) As List(Of String)
                Dim paths As List(Of String) = Nothing
                Return If(_byStem.TryGetValue(stem, paths), paths.ToList(), New List(Of String)())
            End Function

            ''' <summary>Die Dateien, die nach dem Namen Duplikate aus darktable oder .dtdata des Bildes
            ''' mit diesem Stamm sein koennen, als Kopie; entschieden wird mit
            ''' DarktableDuplicateService.ExistingAmong.</summary>
            Friend Function DarktableCandidates(imageStem As String) As List(Of String)
                Dim paths As List(Of String) = Nothing
                Return If(_darktableByStem.TryGetValue(imageStem, paths), paths.ToList(), New List(Of String)())
            End Function

            ''' <summary>Die Dateien, die nach dem Namen .rrdata oder .rrhistory des Bildes mit diesem
            ''' Dateinamen sein koennen, als Kopie; entschieden wird mit RrdataSidecarService.ExistingFor.</summary>
            Friend Function RrdataCandidates(imageName As String) As List(Of String)
                Dim paths As List(Of String) = Nothing
                Return If(_rrdataByImageName.TryGetValue(imageName, paths), paths.ToList(), New List(Of String)())
            End Function

            ''' <summary>Liegt ein Bild dieses Dateinamens im Ordner? Stamm nach PathIdentity, Endung in
            ''' beliebiger Schreibweise, wie DarktableDuplicateService es fuer das echte Bild verlangt.</summary>
            Friend Function HasImageNamed(fileName As String) As Boolean
                Dim paths As List(Of String) = Nothing
                If Not _byStem.TryGetValue(Path.GetFileNameWithoutExtension(fileName), paths) Then Return False
                Dim extension = Path.GetExtension(fileName)
                Return paths.Any(Function(p) String.Equals(Path.GetExtension(p), extension, StringComparison.OrdinalIgnoreCase))
            End Function

            Friend Sub Add(filePath As String)
                If Not _all.Add(filePath) Then Return
                AddTo(_byStem, Path.GetFileNameWithoutExtension(filePath), filePath)
                Dim name = Path.GetFileName(filePath)
                For Each imageStem In DarktableDuplicateService.ImageStemsFor(name)
                    AddTo(_darktableByStem, imageStem, filePath)
                Next
                For Each imageName In RrdataSidecarService.ImageNamesFor(name)
                    AddTo(_rrdataByImageName, imageName, filePath)
                Next
            End Sub

            Friend Sub Remove(filePath As String)
                If Not _all.Remove(filePath) Then Return
                RemoveFrom(_byStem, Path.GetFileNameWithoutExtension(filePath), filePath)
                Dim name = Path.GetFileName(filePath)
                For Each imageStem In DarktableDuplicateService.ImageStemsFor(name)
                    RemoveFrom(_darktableByStem, imageStem, filePath)
                Next
                For Each imageName In RrdataSidecarService.ImageNamesFor(name)
                    RemoveFrom(_rrdataByImageName, imageName, filePath)
                Next
            End Sub

            Private Shared Sub AddTo(index As Dictionary(Of String, List(Of String)), key As String, filePath As String)
                Dim paths As List(Of String) = Nothing
                If Not index.TryGetValue(key, paths) Then
                    paths = New List(Of String)()
                    index(key) = paths
                End If
                paths.Add(filePath)
            End Sub

            Private Shared Sub RemoveFrom(index As Dictionary(Of String, List(Of String)), key As String, filePath As String)
                Dim paths As List(Of String) = Nothing
                If index.TryGetValue(key, paths) Then
                    paths.RemoveAll(Function(p) String.Equals(p, filePath, PathIdentity.Comparison))
                End If
            End Sub

            ''' <summary>Aelter als eine Sekunde, mindestens aber als das Vierfache der Lesezeit. Ohne
            ''' den zweiten Teil waere eine Liste, deren Lesen auf einer langsamen Freigabe laenger
            ''' dauert als die Sekunde, schon bei der Rueckgabe veraltet, und jedes Bild laese den
            ''' Ordner neu. So geht hoechstens ein Fuenftel der Zeit ins Lesen.</summary>
            Friend ReadOnly Property IsStale As Boolean
                Get
                    Return (DateTime.UtcNow - ReadUtc).TotalSeconds > Math.Max(MaxAgeSeconds, 4.0 * ReadSeconds)
                End Get
            End Property

            Friend Shared Function Read(folder As String) As StemListing
                Dim readUtc = DateTime.UtcNow
                Dim listing = New StemListing With {.ReadUtc = readUtc}
                For Each file In Directory.EnumerateFiles(folder)
                    listing.Add(file)
                Next
                listing.ReadSeconds = (DateTime.UtcNow - readUtc).TotalSeconds
                Return listing
            End Function
        End Class

        ''' <summary>Traegt in die Zielliste des laufenden Stapels nach, was er selbst in einen
        ''' Ordner gelegt oder daraus genommen hat. Ohne das saehe ein Stapel, der erst foto.jpg und
        ''' danach foto.cr2 samt foto.xmp ins selbe Ziel kopiert, das eben kopierte JPEG nicht, und
        ''' die XMP landete unter dem gemeinsamen Stamm. Ohne Stapel oder ohne Liste nichts.</summary>
        Private Shared Sub NoteInBatch(filePath As String, added As Boolean)
            Dim scope = _currentStemScope.Value
            If scope Is Nothing OrElse String.IsNullOrEmpty(filePath) Then Return
            Dim folder = Path.GetDirectoryName(filePath)
            If String.IsNullOrEmpty(folder) Then Return
            SyncLock scope.TargetListings
                Dim listing As StemListing = Nothing
                If Not scope.TargetListings.TryGetValue(folder, listing) Then Return
                If added Then listing.Add(filePath) Else listing.Remove(filePath)
            End SyncLock
        End Sub

        ' AsyncLocal und nicht je Faden: die Stapel laufen ueber Await und Task.Run.
        Private Shared ReadOnly _currentStemScope As New Threading.AsyncLocal(Of SidecarBatch)()

        ''' <summary>Fuer die Dauer des Using entscheidet ein Stapel ueber geteilte Stamm-XMP erst an
        ''' seinem Ende (siehe den Block oben). Um die Schleife eines Stapels legen, der Bilder
        ''' verschiebt, umbenennt oder loescht, und danach <see cref="SidecarBatch.Finish"/> rufen.</summary>
        Public Shared Function BatchScope() As SidecarBatch
            Dim scope = New SidecarBatch(_currentStemScope.Value)
            _currentStemScope.Value = scope
            Return scope
        End Function

        Private Shared Sub AddPending(scope As SidecarBatch, removal As PendingStemRemoval)
            SyncLock scope.Pending
                scope.Pending.Add(removal)
            End SyncLock
        End Sub

        ''' <summary>Das Ende eines Stapels: Ordner fuer Ordner EINE frische Aufzaehlung, und gleich
        ''' danach wird jede vorgemerkte Stamm-XMP dieses Ordners entfernt, deren Bild kein Geschwister
        ''' mehr hat und die beim Verschieben bytegleich am Ziel liegt. Liefert die Pfade, bei denen das
        ''' Entfernen scheiterte; was unsicher ist, bleibt stehen und zaehlt nicht als Fehler.
        '''
        ''' Je Ordner gelesen und SOFORT abgearbeitet, nicht alle Ordner vorweg: die Zeit zwischen
        ''' Lesen und Entfernen ist so nur die eines Ordners. Ganz schliessen laesst sie sich nicht,
        ''' das gilt fuer jede Pruefung vor einer Dateioperation, auch ausserhalb eines Stapels. Liegt
        ''' am urspruenglichen Bildpfad inzwischen wieder eine Datei, gehoert die XMP ihr und bleibt.</summary>
        Private Shared Function FinishPendingStemRemovals(pending As List(Of PendingStemRemoval)) As List(Of String)
            Dim failed As New List(Of String)()
            If pending Is Nothing OrElse pending.Count = 0 Then Return failed
            For Each folderGroup In pending.GroupBy(Function(r) If(Path.GetDirectoryName(r.ImagePath), ""), PathIdentity.Comparer)
                If String.IsNullOrEmpty(folderGroup.Key) Then Continue For
                ' Nach Stamm geordnet: ein grosser Ordner wird gelesen und dann je Bild nur noch
                ' nachgeschlagen. Dauert das Abarbeiten (der Papierkorb ist unter Linux ein eigener
                ' Prozess je Datei), wird nach StemListing.MaxAgeSeconds neu gelesen.
                Dim listing As StemListing = Nothing
                For Each removal In folderGroup
                    Try
                        ' ERST DEN ORDNER LESEN, dann fragen, was da ist. File.Exists sagt auch bei
                        ' einer weggebrochenen Freigabe "fehlt", und die XMP waere still uebergangen
                        ' worden; die Aufzaehlung wirft dann und wird gemeldet.
                        If listing Is Nothing OrElse listing.IsStale Then
                            Try
                                listing = StemListing.Read(folderGroup.Key)
                            Catch ex As Exception
                                ' Ordner nicht lesbar: im Zweifel bleiben alle stehen, und der
                                ' Nutzer erfaehrt es. Ob sie noch da sind, laesst sich nicht sagen.
                                DiagnosticLogService.LogException("Sidecar.FinishStemXmp", ex)
                                failed.AddRange(folderGroup.SkipWhile(Function(r) r IsNot removal).Select(Function(r) r.StemXmp).
                                                Except(failed, PathIdentity.Comparer))
                                Exit For
                            End Try
                        End If
                        ' ALLEIN DIE LISTE sagt, was da ist, nachgefuehrt um das, was dieser Abschluss
                        ' selbst entfernt oder zurueckgelegt hat (zwei Bilder desselben Stamms hatten
                        ' dieselbe XMP vorgemerkt). Kein File.Exists: das sagt bei einer Freigabe, die
                        ' nach dem Lesen wegbricht, still "fehlt". Ist sie weg, wirft der Versuch
                        ' unten, und die XMP wird gemeldet.
                        If Not listing.Contains(removal.StemXmp) Then Continue For
                        Dim sameStem = listing.WithStem(Path.GetFileNameWithoutExtension(removal.ImagePath))
                        If removal.AsideOriginal IsNot Nothing Then
                            ' Beiseitegelegt beim Ersetzen: das neue Bild am Ziel zaehlt nicht als
                            ' Geschwister, jedes andere schon. Dann gehoerte die XMP auch ihm.
                            If HasStemSiblingAmong(sameStem, removal.ImagePath) Then
                                If listing.Contains(removal.AsideOriginal) Then
                                    ' Der Name ist inzwischen belegt: die alte Fassung bleibt unter dem
                                    ' Beiseite-Namen liegen und wird gemeldet.
                                    failed.Add(removal.StemXmp)
                                Else
                                    File.Move(removal.StemXmp, removal.AsideOriginal)
                                    XmpSidecarService.ForgetFolderListing(folderGroup.Key)
                                    listing.Remove(removal.StemXmp)
                                    listing.Add(removal.AsideOriginal)
                                End If
                            Else
                                DeleteExisting(removal.StemXmp)
                                listing.Remove(removal.StemXmp)
                            End If
                            Continue For
                        End If
                        If listing.Contains(removal.ImagePath) Then Continue For
                        If HasStemSiblingAmong(sameStem, removal.ImagePath) Then Continue For
                        If removal.CopyAt IsNot Nothing Then
                            ' Die Kopie liegt in einem anderen Ordner. Fehlt sie, bleibt die Quelle und
                            ' wird gemeldet; ist sie anders (eine fremde XMP am Ziel), hat das Mitnehmen
                            ' das schon gemeldet.
                            If Not File.Exists(removal.CopyAt) Then Throw New IOException("Kopie am Ziel nicht da: " & removal.CopyAt)
                            If Not File.ReadAllBytes(removal.StemXmp).AsSpan().SequenceEqual(File.ReadAllBytes(removal.CopyAt)) Then Continue For
                            DeleteExisting(removal.StemXmp)
                        ElseIf removal.UseTrash Then
                            If Not removal.MoveToTrash(removal.StemXmp) Then Throw New IOException("Papierkorb nicht verfuegbar: " & removal.StemXmp)
                        Else
                            DeleteExisting(removal.StemXmp)
                        End If
                        listing.Remove(removal.StemXmp)
                    Catch ex As Exception
                        DiagnosticLogService.LogException("Sidecar.FinishStemXmp", ex)
                        failed.Add(removal.StemXmp)
                    End Try
                Next
            Next
            Return failed
        End Function

        ''' <summary>Loescht eine Datei, von der die Liste sagt, dass sie da ist. File.Delete wirft
        ''' bei einer fehlenden Datei NICHT; ist sie danach nicht weg, ebenso wenig. Deshalb danach
        ''' geprueft: steht sie noch da oder laesst sich das nicht sagen, ist es ein Fehler.</summary>
        Private Shared Sub DeleteExisting(filePath As String)
            File.Delete(filePath)
            If File.Exists(filePath) Then Throw New IOException("nicht entfernt: " & filePath)
        End Sub

        ''' <summary>Liegt neben der Datei noch eine ANDERE Datei desselben Stamms (foto.jpg neben
        ''' foto.cr2)? Begleitdateien und die Datei selbst zaehlen nicht.</summary>
        Private Shared Function HasStemSibling(imagePath As String) As Boolean
            Try
                Dim folder = Path.GetDirectoryName(imagePath)
                Dim stem = Path.GetFileNameWithoutExtension(imagePath)
                If String.IsNullOrEmpty(folder) OrElse Not Directory.Exists(folder) Then Return False
                Return HasStemSiblingAmong(Directory.EnumerateFiles(folder, stem & ".*"), imagePath)
            Catch ex As Exception
                ' Im Zweifel annehmen, dass eine andere Datei die XMP noch braucht: dann wird kopiert
                ' statt verschoben und nicht geloescht - lieber eine Kopie zu viel als eine verloren.
                DiagnosticLogService.LogException("Sidecar.HasStemSibling", ex)
                Return True
            End Try
        End Function

        ''' <summary>Dieselbe Frage ueber eine schon gelesene Liste von Pfaden desselben Ordners.</summary>
        Private Shared Function HasStemSiblingAmong(candidates As IEnumerable(Of String), imagePath As String) As Boolean
            Dim stem = Path.GetFileNameWithoutExtension(imagePath)
            For Each candidate In candidates
                If String.Equals(candidate, imagePath, PathIdentity.Comparison) Then Continue For
                If Not String.Equals(Path.GetFileNameWithoutExtension(candidate), stem, PathIdentity.Comparison) Then Continue For
                If IsStemCompanion(candidate) Then Continue For
                Return True
            Next
            Return False
        End Function

        ''' <summary>Ist die Datei nach ihrer Endung ein Begleiter und kein Bild? Auch die
        ''' Bearbeitungsliste eines Telefons und die ausgelagerten Masken.</summary>
        Friend Shared Function IsStemCompanion(filePath As String) As Boolean
            Dim ext = Path.GetExtension(filePath)
            Return String.Equals(ext, ".xmp", StringComparison.OrdinalIgnoreCase) OrElse
                   String.Equals(ext, Extension, StringComparison.OrdinalIgnoreCase) OrElse
                   StemFileExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase)
        End Function

        ' ── Wem die ersetzte Form "foto.xmp" gehoert ─────────────────────────────
        ' Die angehaengte Form ("foto.cr2.xmp") gehoert immer genau ihrer Datei. Die ersetzte
        ' ("foto.xmp") passt auf jede Datei des Stamms und bekommt deshalb genau einen Eigentuemer,
        ' nach Rang (ReplacedXmpRank):
        '
        '   3  eine proprietaere RAW (foto.cr2, foto.arw): ihr gehoert foto.xmp immer, auch neben
        '      einer zweiten proprietaeren RAW (dann teilen sich beide die Datei wie bisher);
        '   2  eine DNG: ihr gehoert foto.xmp, ausser es liegt eine proprietaere RAW daneben. Das
        '      Referenzprogramm schreibt in eine DNG selbst und legt Beistelldateien nur fuer
        '      proprietaere RAW an; eine foto.xmp neben foto.arw und foto.dng ist die der ARW;
        '   1  jedes andere Bild (JPEG, PNG, TIFF, HEIC, PSD ...): ihm gehoert foto.xmp nur ohne ein
        '      anderes Bild oder eine RAW desselben Stamms. Zwei Bilder gleichen Rangs (foto.jpg
        '      neben foto.png) lesen sie beide NICHT, beide nutzen nur ihre angehaengte Form;
        '   0  Video und Projektbuendel (.fpx): sie zaehlen als Geschwister nicht, ein Bild daneben
        '      behaelt seine foto.xmp (das Standbild eines Live Photos neben seinem Film, ein Foto
        '      neben seinem Projekt). Selbst bekommen sie foto.xmp nur ohne hoeheren Rang daneben.
        '
        ' Wer foto.xmp nicht besitzt, liest und schreibt nur die angehaengte Form
        ' (XmpSidecarService.FindSidecar, SidecarPathToCreate, FolderSidecarStamps.StampFor, auf dem
        ' Server NextcloudService.ReplacedXmpBelongsToSibling).

        ''' <summary>Der Rang einer Datei bei der Frage, wem "foto.xmp" gehoert; -1 fuer alles, was
        ''' kein Medium ist (Begleitdateien, Textdateien). Siehe den Block oben.</summary>
        Private Shared Function ReplacedXmpRank(filePath As String) As Integer
            Dim ext = Path.GetExtension(filePath).ToLowerInvariant()
            If ext = ".dng" Then Return 2
            If RawPreviewService.IsCameraRaw(filePath) Then Return 3
            If Not MediaFileTypes.IsDisplayable(filePath) Then Return -1
            If MediaFileTypes.IsVideo(filePath) OrElse ext = ".fpx" Then Return 0
            Return 1
        End Function

        ''' <summary>Gehoert die ersetzte Form "foto.xmp" einer ANDEREN Datei desselben Stamms als
        ''' <paramref name="imagePath"/>? Dann liest und schreibt die Datei nur ihre angehaengte Form
        ''' "foto.jpg.xmp". Regel im Block oben.
        '''
        ''' Laesst sich der Ordner nicht auflisten (Ausfuehr-, aber kein Leserecht), wird je
        ''' Medienendung nach dem Namen gefragt, klein und gross geschrieben; das geht ohne Leserecht.
        ''' Eine Endung in gemischter Schreibweise ("foto.Cr2") sieht nur die Auflistung. Scheitert
        ''' auch das, True: eine XMP, die einer anderen Datei gehoeren kann, wird im Zweifel nicht
        ''' angefasst.</summary>
        Friend Shared Function ReplacedXmpBelongsToSibling(imagePath As String) As Boolean
            If String.IsNullOrWhiteSpace(imagePath) OrElse ReplacedXmpRank(imagePath) = 3 Then Return False
            Dim folder As String = Nothing
            Dim stem As String = Nothing
            Try
                folder = Path.GetDirectoryName(imagePath)
                stem = Path.GetFileNameWithoutExtension(imagePath)
                If String.IsNullOrEmpty(folder) OrElse Not Directory.Exists(folder) Then Return False
                Return ReplacedXmpBelongsToSiblingAmong(Directory.EnumerateFiles(folder, stem & ".*"), imagePath)
            Catch ex As Exception
                DiagnosticLogService.LogException("Sidecar.ReplacedXmpBelongsToSibling", ex)
            End Try
            Try
                Dim found As New List(Of String)()
                For Each ext In MediaFileTypes.Displayable
                    Dim lower = Path.Combine(folder, stem & ext)
                    If File.Exists(lower) Then found.Add(lower)
                    Dim upper = Path.Combine(folder, stem & ext.ToUpperInvariant())
                    If Not PathIdentity.IgnoresCase AndAlso File.Exists(upper) Then found.Add(upper)
                Next
                Return ReplacedXmpBelongsToSiblingAmong(found, imagePath)
            Catch ex As Exception
                DiagnosticLogService.LogException("Sidecar.ReplacedXmpBelongsToSibling", ex)
                Return True
            End Try
        End Function

        ''' <summary>Dieselbe Frage ueber eine schon gelesene Liste von Pfaden desselben Ordners
        ''' (auch Namen auf dem Server). Die Datei selbst und Pfade anderen Stamms zaehlen nicht.</summary>
        Friend Shared Function ReplacedXmpBelongsToSiblingAmong(candidates As IEnumerable(Of String), imagePath As String) As Boolean
            Dim own = ReplacedXmpRank(imagePath)
            If own = 3 Then Return False
            Dim stem = Path.GetFileNameWithoutExtension(imagePath)
            For Each candidate In candidates
                If String.Equals(candidate, imagePath, PathIdentity.Comparison) Then Continue For
                If Not String.Equals(Path.GetFileNameWithoutExtension(candidate), stem, PathIdentity.Comparison) Then Continue For
                Dim rank = ReplacedXmpRank(candidate)
                If rank > own Then Return True
                If rank = 1 AndAlso own = 1 Then Return True
            Next
            Return False
        End Function

        ''' <summary>Nur die Drehung aus dem Sidecar (0/90/180/270; 0 wenn keiner da ist). Der
        ''' ANZEIGE-Weg braucht ausschliesslich diesen einen Wert: Viewer, Filmstreifen und Kacheln
        ''' zeigen die schnelle eingebettete RAW-Vorschau, nicht die entwickelte Datei - Belichtung
        ''' und Farbe aus dem Rezept wirken dort bewusst nicht, die Geometrie muss aber stimmen,
        ''' sonst haette das Drehen im Viewer sichtbar keine Wirkung.
        '''
        ''' Ergebnisse werden je Sidecar-Zeitstempel gemerkt: der Aufruf sitzt im Thumbnail-Pfad und
        ''' liefe sonst pro Kachel durch einen XML-Parse.</summary>
        Public Shared Function ReadRotationDegrees(rawPath As String) As Integer
            Return If(ReadDisplayFacts(rawPath)?.Degrees, 0)
        End Function

        ''' <summary>Soll die Kachel dieser Datei ENTWICKELT gezeigt werden, auch wenn die Einstellung
        ''' "Entwickelte RAW-Vorschau" aus ist? Der Vermerk steht als Attribut in der .fpxmp und wird
        ''' gesetzt, wenn der Stapel "Anpassungen anwenden" ein Rezept schreibt: sonst saehe man in
        ''' der Galerie nichts von dem, was man gerade ueber eine Serie gelegt hat.
        '''
        ''' EINMAL GESETZT, BLEIBT ER. Jeder spaetere Schreiber (Editor, Katalog, naechster Stapel)
        ''' uebernimmt ihn, siehe TryWriteCore. Sonst fiele die Kachel nach dem ersten Nachbessern im
        ''' Editor auf das Kamerabild zurueck, obwohl gerade dort mehr Bearbeitung drinsteckt.
        '''
        ''' In der .fpxmp und nicht im Kachelspeicher, weil er mit der Datei wandern muss (Verschieben,
        ''' Umbenennen, Leeren des Caches) und weil die .fpxmp je Kachel ohnehin schon gelesen wird,
        ''' fuer die Drehung. Beide Werte kommen deshalb aus demselben gemerkten Lesevorgang.</summary>
        Public Shared Function ReadDevelopedThumbnail(rawPath As String) As Boolean
            Return If(ReadDisplayFacts(rawPath)?.DevelopedThumbnail, False)
        End Function

        ''' <summary>Wird die Kachel dieser Datei entwickelt gezeigt, auch mit ausgeschalteter
        ''' Einstellung? Ja mit dem Vermerk dafuer (<see cref="ReadDevelopedThumbnail"/>) UND fuer jede
        ''' Datei, deren Begleitdatei sie als bearbeitet fuehrt: wer ein Bild bearbeitet und
        ''' speichert, will die Bearbeitung an der Kachel sehen, nicht die Vorschau der Kamera.
        '''
        ''' Nur der Vermerk "bearbeitet", wie er in der Datei steht. Eine aeltere Begleitdatei ohne ihn
        ''' wird hier nicht mit den Startwerten verglichen: das oeffnete je Kachel die RAW.</summary>
        Public Shared Function ShowsDevelopedThumbnail(rawPath As String) As Boolean
            Dim facts = ReadDisplayFacts(rawPath)
            Return facts IsNot Nothing AndAlso (facts.DevelopedThumbnail OrElse facts.EditedAttribute.GetValueOrDefault())
        End Function

        Private Shared Function ReadDisplayFacts(rawPath As String) As CachedDisplayFacts
            If String.IsNullOrWhiteSpace(rawPath) Then Return Nothing
            Dim sidecar = SidecarPathFor(rawPath)
            Dim stampTicks As Long
            ' Jede Variante hat ihre eigenen Werte, alle haengen am Zeitstempel der einen Datei.
            Dim factsKey = VariantKey.Make(sidecar, VariantKey.IdOf(rawPath))
            Dim cached As CachedDisplayFacts = Nothing
            _displayFactsCache.TryGetValue(factsKey, cached)
            Try
                If Not File.Exists(sidecar) Then
                    ' File.Exists sagt auch bei einem Zugriffsfehler False. War hier vorher eine
                    ' Bearbeitung, wird deshalb nachgefragt: nur eine wirklich fehlende Datei zaehlt.
                    If cached IsNot Nothing AndAlso ProbeSidecar(sidecar) = SidecarReadResult.Unreadable Then
                        NoteUnreadableRead()
                        Return cached
                    End If
                    Return Nothing
                End If
                stampTicks = File.GetLastWriteTimeUtc(sidecar).Ticks
            Catch
                NoteUnreadableRead()
                Return cached
            End Try
            If cached IsNot Nothing AndAlso cached.StampTicks = stampTicks Then Return cached

            Dim developedThumbnail As Boolean
            Dim editedAttribute As Boolean? = Nothing
            Dim adjustments As ImageAdjustments = Nothing
            Dim state = ReadRecipeCore(rawPath, adjustments, developedThumbnail, editedAttribute)
            If state = SidecarReadResult.Missing Then Return Nothing
            If state = SidecarReadResult.Unreadable Then
                ' EIN FEHLSCHLAG WIRD NICHT GEMERKT: ein kurzer Aussetzer des Netzlaufwerks nahm der
                ' Datei sonst Drehung und "bearbeitet", bis sie sich wieder aenderte. Bis zum naechsten
                ' Mal gilt, was zuletzt lesbar war, sonst das Wenige, das die Datei hergab (die
                ' Vermerke einer neueren Fassung).
                Return If(cached, New CachedDisplayFacts(stampTicks, 0, developedThumbnail, editedAttribute))
            End If
            Dim degrees As Integer = 0
            If adjustments IsNot Nothing Then
                ' DIESELBE REGEL WIE IM EDITOR (EditorViewModel.AppliedTransformState): Drehung und
                ' Spiegelung sind nicht vertauschbar. Eine einzelne Spiegelung kehrt den Drehsinn
                ' um, also geht die Drehung eines Schrittes mit umgekehrtem Vorzeichen ein, wenn
                ' vor ihm eine ungerade Zahl von Spiegelungen steht. Blosses Aufsummieren gab
                ' "spiegeln, dann 90 Grad" dieselbe Zahl wie "90 Grad, dann spiegeln", und die
                ' Kachel lag danach quer.
                ' Die oberen Felder zaehlen nicht mehr mit: sie werden beim Laden geraeumt
                ' (FpxService), die Drehung steht ausschliesslich in den Schritten.
                Dim flipH = False, flipV = False
                If adjustments.GeometryOperations IsNot Nothing Then
                    For Each operation In adjustments.GeometryOperations
                        If operation Is Nothing OrElse operation.Adjustments Is Nothing Then Continue For
                        If Not String.Equals(operation.Kind, "transform", StringComparison.OrdinalIgnoreCase) Then Continue For
                        Dim a = operation.Adjustments
                        degrees += If(flipH Xor flipV, -a.RotationDegrees, a.RotationDegrees)
                        flipH = flipH Xor a.FlipHorizontal
                        flipV = flipV Xor a.FlipVertical
                    Next
                End If
                degrees = ImageOrientationService.NormalizeQuarterTurn(degrees)
            End If
            Dim facts = New CachedDisplayFacts(stampTicks, degrees, developedThumbnail, editedAttribute)
            _displayFactsCache(factsKey) = facts
            Return facts
        End Function

        Private NotInheritable Class CachedDisplayFacts
            Public ReadOnly StampTicks As Long
            Public ReadOnly Degrees As Integer
            Public ReadOnly DevelopedThumbnail As Boolean
            ''' Der Vermerk, wie er in der Datei steht; Nothing in einer aelteren Datei ohne ihn.
            Public ReadOnly EditedAttribute As Boolean?
            ''' Ohne Vermerk: das Ergebnis des Vergleichs mit den Startwerten, erst bei der ersten
            ''' Frage danach gerechnet (IsEditedFile). Die Drehung der Kachel braucht ihn nicht, und er
            ''' liest die Metadaten der RAW.
            Public ComparedEdited As Boolean?
            Public Sub New(stampTicks As Long, degrees As Integer, developedThumbnail As Boolean,
                           editedAttribute As Boolean?)
                Me.StampTicks = stampTicks
                Me.Degrees = degrees
                Me.DevelopedThumbnail = developedThumbnail
                Me.EditedAttribute = editedAttribute
            End Sub
        End Class

        Private Shared ReadOnly _displayFactsCache As New ConcurrentDictionary(Of String, CachedDisplayFacts)(PathIdentity.Comparer)

        Private Const DevelopedThumbnailAttribute As String = "developedThumbnail"
        Private Const EditedAttribute As String = "edited"

        ''' <summary>Die Startwerte einer Datei ohne Bearbeitung: bei einer RAW die des Editors
        ''' (ImageAdjustments.ForUneditedRaw, mit Grundbelichtung und Kamerakalibrierung), sonst ein
        ''' neutrales Rezept. <paramref name="chdkVersion"/>: die Fassung der CHDK-Entwicklung, deren
        ''' Startwerte gemeint sind (ImageAdjustments.ForUneditedRaw); kleiner null die eines neuen
        ''' Rezepts. Wer ein vorhandenes Rezept mit den Startwerten vergleicht, gibt dessen Fassung
        ''' mit: eine alte Bearbeitung einer CHDK-DNG startet mit Belichtung 0.
        ''' <paramref name="withCaptureWhiteBalance"/> False fuer den blossen Vergleich: der
        ''' Aufnahme-Anker gehoert der Datei und zaehlt dort nicht (ImageAdjustments.ForUneditedRaw).</summary>
        Public Shared Function StartValuesFor(path As String, Optional chdkVersion As Integer = -1,
                                              Optional withCaptureWhiteBalance As Boolean = True,
                                              Optional withCameraProfileDefault As Boolean = True) As ImageAdjustments
            Dim file = VariantKey.FileOf(path)
            Return If(RawPreviewService.IsSupportedRaw(file),
                      ImageAdjustments.ForUneditedRaw(file, chdkVersion:=chdkVersion, withCaptureWhiteBalance:=withCaptureWhiteBalance,
                                                      withCameraProfileDefault:=withCameraProfileDefault),
                      New ImageAdjustments())
        End Function

        ''' <summary>Ist diese Datei bearbeitet? Ein Projektbuendel (.fpx) immer; jedes Rezeptformat
        ''' (RAW, PSD, JPG, PNG, TIFF und die uebrigen aus IsRecipeFormat), wenn seine Begleitdatei den
        ''' Vermerk traegt oder, in einer aelteren Datei ohne ihn, ihr Rezept von den Startwerten
        ''' abweicht. Eine Begleitdatei allein ist KEIN Beleg: bei RAW und PSD entsteht sie schon
        ''' durch einen Stern oder ein Stichwort. Ohne Begleitdatei gilt eine Datei als unbearbeitet,
        ''' auch ein JPG, in dessen Bildpunkte eine Bearbeitung gespeichert wurde. Liest dieselbe
        ''' gemerkte Datei wie die Drehung der Kachel.</summary>
        Public Shared Function IsEditedFile(path As String) As Boolean
            If String.IsNullOrWhiteSpace(path) Then Return False
            If FpxService.IsFpx(path) Then Return True
            If Not IsRecipeFormat(path) Then Return False
            Dim facts = ReadDisplayFacts(path)
            If facts Is Nothing Then Return False
            If facts.EditedAttribute.HasValue Then Return facts.EditedAttribute.Value
            ' Eine aeltere Begleitdatei ohne Vermerk: der nachsichtige Vergleich mit den Startwerten,
            ' gemerkt mit den uebrigen Werten dieses Zeitstempels und NICHT zurueckgeschrieben - im
            ' Bestand schreibt nur ein bewusstes Speichern. Beim naechsten Speichern steht der echte
            ' Vermerk darin.
            If Not facts.ComparedEdited.HasValue Then
                Dim adjustments As ImageAdjustments = Nothing
                ' Ein Lesefehler sagt nichts darueber, ob die Datei bearbeitet ist, und wird nicht gemerkt.
                If ReadStoredRecipe(path, adjustments) <> SidecarReadResult.Read Then Return False
                facts.ComparedEdited = IsEditedByRule(path, adjustments, Nothing)
            End If
            Return facts.ComparedEdited.Value
        End Function

        ''' <summary>Die Regel von <see cref="IsEditedFile"/> fuer ein Rezept, wie es in der Datei
        ''' steht: traegt die Datei den Vermerk "bearbeitet", gilt er
        ''' (<paramref name="editedMark"/>, bei einer Variante der ihre); sonst der nachsichtige
        ''' Vergleich mit den Startwerten derselben Fassung. EINE Stelle fuer die Anzeige und fuer
        ''' die Fassung der CHDK-Entwicklung beim Lesen (<see cref="ApplyChdkVersionOnRead"/>).
        '''
        ''' Verglichen wird mit den Startwerten OHNE die Profilvorgabe der Kamera
        ''' (CameraProfileDefaults): eine Datei ohne Vermerk stammt aus der Zeit davor, ihr
        ''' unbearbeitetes Rezept steht im Standard mit der Kalibrierung je Modell. Mit der Vorgabe
        ''' verglichen gaelte sie als bearbeitet, sobald eine Vorgabe fuer ihre Kamera besteht.</summary>
        Private Shared Function IsEditedByRule(path As String, adjustments As ImageAdjustments, editedMark As Boolean?) As Boolean
            If editedMark.HasValue Then Return editedMark.Value
            If CarriesNoRecipe(adjustments, editedMark) Then Return False
            Return adjustments IsNot Nothing AndAlso
                   adjustments.IsEditedComparedTo(StartValuesFor(path, adjustments.ChdkDevelopmentVersion, withCaptureWhiteBalance:=False,
                                                                 withCameraProfileDefault:=False), lenient:=True)
        End Function

        ''' <summary>Traegt die Begleitdatei gar kein Rezept, nur Sterne, Etikett, Favorit, Stichwoerter,
        ''' Titel, Ort oder andere Metadaten? Ihre Schreiber (<see cref="TryWriteCatalog"/>,
        ''' <see cref="TryWriteDescription"/>, <see cref="TryImportMetadataFromForeignCatalog"/>) legen
        ''' eine fehlende Datei mit einem neuen, neutralen Rezept an, weil das Format eines verlangt.
        ''' Das ist ein Platzhalter und keine Entwicklung.
        '''
        ''' SO IST ER VON EINER BEARBEITUNG ZU UNTERSCHEIDEN, auch von einer, die alle Regler auf 0
        ''' stellt: der Editor schreibt immer die Masse der Quelle ins Rezept (SourceWidthPixels), und
        ''' die uebrigen Bearbeitungswege (Drehen, Stapel, Einfuegen) setzen auf den Startwerten auf
        ''' oder haengen einen Schritt an; seit es den Vermerk "bearbeitet" gibt, setzen sie ihn dazu.
        ''' Verglichen wird deshalb das GANZE Rezept mit einem neuen: jeder Wert, jedes unbekannte Feld
        ''' und der Vermerk machen es zu einem Rezept, das bleibt, wie es ist.</summary>
        Private Shared Function CarriesNoRecipe(adjustments As ImageAdjustments, editedMark As Boolean?) As Boolean
            If adjustments Is Nothing OrElse editedMark.GetValueOrDefault() Then Return False
            ' Der Regelfall einer Bearbeitung, ohne Serialisieren.
            If adjustments.SourceWidthPixels <> 0 OrElse adjustments.Exposure <> 0.0F Then Return False
            Dim copy = adjustments.Clone()
            ' Zwei Vorgaben haben sich geaendert, seit es solche Dateien gibt: das Verfahren der
            ' Rauschminderung (ohne Staerke bedeutungslos) und die Farbe der Leinwand (ohne Leinwand
            ' ebenso). Ein Platzhalter von damals traegt die alten.
            Dim neutral As New ImageAdjustments()
            If copy.NoiseReduction = 0.0F Then copy.NoiseReductionMethod = neutral.NoiseReductionMethod
            If copy.GeometryOperations Is Nothing OrElse copy.GeometryOperations.Count = 0 Then
                copy.CanvasBackgroundColor = neutral.CanvasBackgroundColor
            End If
            Return String.Equals(NormalizedRecipe(copy), NeutralRecipeKey.Value, StringComparison.Ordinal)
        End Function

        ''' <summary>Ein neues Rezept in der Form von <see cref="NormalizedRecipe"/>.</summary>
        Private Shared ReadOnly NeutralRecipeKey As New Lazy(Of String)(Function() NormalizedRecipe(New ImageAdjustments()))

        ''' <summary>Das Rezept, mit dem ein Leser entwickelt, aus dem gespeicherten: traegt die
        ''' Begleitdatei einer RAW gar keines (<see cref="CarriesNoRecipe"/>), sind es die Startwerte,
        ''' mit denen die Datei auch ohne Begleitdatei entwickelt (ImageAdjustments.ForUneditedRaw).
        ''' Sonst naehme ein Stern der Aufnahme ihre Grundbelichtung, die Farbrauschminderung, Schaerfe
        ''' und Kalibrierung.
        '''
        ''' BEIM LESEN UND NICHT BEIM ANLEGEN: in die Datei geschriebene Startwerte waeren die jenes
        ''' Tages. Aendern sich Kameratabelle oder Einstellungen, entwickelte eine RAW mit Stern anders
        ''' als dieselbe ohne. So gelten immer die von jetzt, auch fuer schon vorhandene Dateien, und
        ''' die Datei bleibt unberuehrt.</summary>
        Private Shared Sub ApplyRulesOnRead(rawPath As String, ByRef adjustments As ImageAdjustments, editedMark As Boolean?)
            If CarriesNoRecipe(adjustments, editedMark) Then
                Dim file = VariantKey.FileOf(rawPath)
                If RawPreviewService.IsSupportedRaw(file) Then
                    adjustments = ImageAdjustments.ForUneditedRaw(file)
                    Return
                End If
            End If
            ApplyChdkVersionOnRead(rawPath, adjustments, editedMark)
        End Sub

        ''' <summary>Ob die Begleitdatei dieser RAW kein Rezept traegt und die Datei deshalb mit den
        ''' Startwerten von jetzt entwickelt. Nein ohne Begleitdatei. Fuer den Kachelnamen.</summary>
        Friend Shared Function DevelopsWithStartValues(rawPath As String) As Boolean
            If Not RawPreviewService.IsSupportedRaw(VariantKey.FileOf(rawPath)) Then Return False
            Dim adjustments As ImageAdjustments = Nothing
            Dim developedThumbnail As Boolean
            Dim edited As Boolean? = Nothing
            ReadRecipeCore(rawPath, adjustments, developedThumbnail, edited)
            Return CarriesNoRecipe(adjustments, edited)
        End Function

        ''' <summary>Die Fassung der CHDK-Entwicklung eines GELESENEN Rezepts
        ''' (ImageAdjustments.ChdkDevelopmentVersion). Eine Begleitdatei von vorher (ohne das Feld)
        ''' an einer CHDK-DNG, Telefon-DNG oder umgewandelten linearen DNG, die nach <see cref="IsEditedByRule"/> keine Bearbeitung traegt, sondern
        ''' nur Sterne, Etikett, Favorit, Stichwoerter oder andere Metadaten, bekommt die aktuelle
        ''' Fassung und deren Startwert der Belichtung (das BaselineExposure der Datei): sie
        ''' entwickelt wie ein Bild ohne Rezept. Die Bearbeitung einer Telefon-DNG, umgewandelten linearen DNG oder verkleinerten
        ''' Canon-RAW bleibt in der Fassung 0 und bitgleich; die einer CHDK-DNG hebt
        ''' <see cref="LiftChdkDevelopment"/>.
        '''
        ''' NUR IM GELESENEN REZEPT, nie in der Datei: jeder Leser (<see cref="TryRead"/>,
        ''' <see cref="ReadRecipe"/>) bekommt dieselbe Antwort, die Schreiber des Katalogs, der
        ''' Beschreibung und des Rezeptabgleichs lesen den gespeicherten Stand
        ''' (<see cref="ReadStoredRecipe"/>). In die Datei kommt die Fassung erst mit einem bewussten
        ''' Speichern.</summary>
        Private Shared Sub ApplyChdkVersionOnRead(rawPath As String, adjustments As ImageAdjustments, editedMark As Boolean?)
            ApplyHighlightColorVersionOnRead(rawPath, adjustments, editedMark)
            ApplyCameraVignettingVersionOnRead(rawPath, adjustments, editedMark)
            ApplyCameraAspectOnRead(rawPath, adjustments, editedMark)
            If adjustments Is Nothing OrElse adjustments.ChdkDevelopmentVersion <> 0 Then Return
            Dim file = VariantKey.FileOf(rawPath)
            If Not RawDecodeService.HasDevelopmentVersion(file) Then Return
            If IsEditedByRule(rawPath, adjustments, editedMark) Then
                LiftChdkDevelopment(file, adjustments)
                Return
            End If
            ' Gebraucht werden nur Fassung und Belichtung, keine Farbfakten. Nur an einer umgewandelten
            ' linearen DNG und einer Schwarzweisskamera aendert die Fassung auch das Aufnahmeweiss: ein Anker von vorher gehoert zum
            ' alten Weg und wird neu gelesen.
            Dim start = ImageAdjustments.ForUneditedRaw(file, withCaptureWhiteBalance:=False, withCameraProfileDefault:=False)
            adjustments.ChdkDevelopmentVersion = start.ChdkDevelopmentVersion
            adjustments.Exposure = start.Exposure
            If (RawDecodeService.IsConvertedLinearDngFile(file) OrElse RawDecodeService.IsMonochromeRawFile(file)) AndAlso adjustments.WhiteBalanceAnchorX > 0.0 Then
                adjustments.WhiteBalanceAnchorX = 0.0
                adjustments.WhiteBalanceAnchorY = 0.0
                adjustments.WhiteBalanceCamera = ""
                adjustments.WhiteBalanceBakedGains = ""
                CaptureWhiteBalanceService.EnsureAnchor(adjustments, file)
            End If
        End Sub

        ''' <summary>Hebt die Bearbeitung einer CHDK-DNG aus der abgeloesten Fassung 0 ihrer
        ''' Entwicklung (ImageAdjustments.ChdkDevelopmentVersion): dort zaehlte die Belichtung von 0
        ''' aus, heute vom BaselineExposure der Datei. Was am Regler verstellt war, bleibt also als
        ''' Abstand zum Startwert erhalten. Fuer jede andere Datei und Fassung aendert sich nichts.
        ''' Gerufen fuer Begleitdateien und fuer das Original in einem Projektbuendel (FpxService).</summary>
        Friend Shared Sub LiftChdkDevelopment(file As String, adjustments As ImageAdjustments)
            If adjustments Is Nothing OrElse adjustments.ChdkDevelopmentVersion <> 0 Then Return
            If String.IsNullOrWhiteSpace(file) OrElse Not RawDecodeService.IsChdkDngFile(file) Then Return
            Dim start = ImageAdjustments.ForUneditedRaw(file, forNegative:=adjustments.NegativeEnabled,
                                                        withCaptureWhiteBalance:=False, withCameraProfileDefault:=False)
            adjustments.ChdkDevelopmentVersion = start.ChdkDevelopmentVersion
            adjustments.Exposure += start.Exposure
            adjustments.SupersededVersionLifted = True
        End Sub

        ''' <summary>Die Fassung der Farbe heller Flaechen eines GELESENEN Rezepts
        ''' (ImageAdjustments.HighlightColorVersion), nach derselben Regel wie
        ''' <see cref="ApplyChdkVersionOnRead"/>: eine Begleitdatei ohne Bearbeitung (nur Sterne,
        ''' Etikett, Stichwoerter) an einer RAW bekommt die aktuelle Fassung und entwickelt wie ein Bild
        ''' ohne Rezept; eine Bearbeitung behaelt ihre. Nur im gelesenen Rezept, nie in der Datei.</summary>
        Private Shared Sub ApplyHighlightColorVersionOnRead(rawPath As String, adjustments As ImageAdjustments, editedMark As Boolean?)
            If adjustments Is Nothing OrElse adjustments.HighlightColorVersion <> 0 Then Return
            If ImageAdjustments.CurrentHighlightColorVersion = 0 Then Return
            Dim file = VariantKey.FileOf(rawPath)
            If Not RawPreviewService.IsSupportedRaw(file) Then Return
            If IsEditedByRule(rawPath, adjustments, editedMark) Then Return
            adjustments.HighlightColorVersion = ImageAdjustments.CurrentHighlightColorVersion
        End Sub

        ''' <summary>Die Fassung des Randabfalls, des Abgleichs eingebauter Kameras und des Crop-Modus eines GELESENEN Rezepts
        ''' (ImageAdjustments.CameraVignettingVersion), nach derselben Regel wie
        ''' <see cref="ApplyHighlightColorVersionOnRead"/>: nur eine Bearbeitung behaelt ihre.</summary>
        Private Shared Sub ApplyCameraVignettingVersionOnRead(rawPath As String, adjustments As ImageAdjustments, editedMark As Boolean?)
            If adjustments Is Nothing OrElse adjustments.CameraVignettingVersion >= ImageAdjustments.CropModeLensVersion Then Return
            ' Eine vermerkte Bearbeitung behaelt ihre; dafuer muss die Datei nicht gelesen werden.
            If editedMark.GetValueOrDefault() Then Return
            Dim version = ImageAdjustments.CameraVignettingVersionForNewRecipe(VariantKey.FileOf(rawPath))
            If version <= adjustments.CameraVignettingVersion OrElse IsEditedByRule(rawPath, adjustments, editedMark) Then Return
            adjustments.CameraVignettingVersion = version
        End Sub

        ''' <summary>Kennzeichnet eine Bearbeitung aus der Zeit vor der Wandlung von PQ- und HLG-Bildern
        ''' (ImageAdjustments.HdrStillVersion): sie behaelt ihr Aussehen. Eine Begleitdatei ohne Bearbeitung zeigt
        ''' das Bild wie ohne sie.
        '''
        ''' ANDERS ALS DIE UEBRIGEN REGELN BEIM LESEN gilt das auch fuer den gespeicherten Stand
        ''' (<see cref="ReadStoredRecipe"/>): ein Stern schreibt das gelesene Rezept zurueck, und ohne das
        ''' Kennzeichen naehme <see cref="StampHdrStill"/> es fuer ein neues.</summary>
        Private Shared Sub MarkHdrStillOnRead(rawPath As String, adjustments As ImageAdjustments, editedMark As Boolean?)
            If adjustments Is Nothing OrElse adjustments.HdrStillVersion <> 0 Then Return
            If Not HdrStillToneMapping.IsHdrStill(VariantKey.FileOf(rawPath)) Then Return
            If IsEditedByRule(rawPath, adjustments, editedMark) Then adjustments.HdrStillVersion = ImageAdjustments.SupersededHdrStillVersion
        End Sub

        ''' <summary>Schreibt die Fassung ins Rezept, das in die Datei geht
        ''' (ImageAdjustments.HdrStillVersionForFile). Ohne Bearbeitung bleibt sie weg: eine Begleitdatei nur mit
        ''' Sternen bleibt fuer aeltere Fassungen lesbar.</summary>
        Private Shared Sub StampHdrStill(rawPath As String, adjustments As ImageAdjustments, edited As Boolean?)
            Dim isEdited = If(edited.HasValue, edited.Value, Not CarriesNoRecipe(adjustments, Nothing))
            adjustments.HdrStillVersion = If(isEdited, ImageAdjustments.HdrStillVersionForFile(VariantKey.FileOf(rawPath), adjustments.HdrStillVersion), 0)
        End Sub

        ''' <summary>Das Seitenverhaeltnis der Kamera eines GELESENEN Rezepts an einer ORF
        ''' (<see cref="KeepFullFrameOfEarlierRecipe"/>), nach derselben Regel wie
        ''' <see cref="ApplyChdkVersionOnRead"/>: nur eine Bearbeitung behaelt ihren Rahmen, eine
        ''' Begleitdatei mit Sternen oder Stichwoertern zeigt den gewaehlten. Nur im gelesenen Rezept,
        ''' nie in der Datei.</summary>
        Private Shared Sub ApplyCameraAspectOnRead(rawPath As String, adjustments As ImageAdjustments, editedMark As Boolean?)
            If adjustments Is Nothing OrElse Not adjustments.RawCameraAspectCrop Then Return
            Dim file = VariantKey.FileOf(rawPath)
            If Not RawDecodeService.HasOlympusRawName(file) Then Return
            If Not IsEditedByRule(rawPath, adjustments, editedMark) Then Return
            KeepFullFrameOfEarlierRecipe(file, adjustments)
        End Sub

        ''' <summary>Nimmt einem bearbeiteten Rezept das Seitenverhaeltnis der Kamera, wenn es am ganzen
        ''' Sensor einer ORF entstand.
        '''
        ''' WOFUER: bis das gewaehlte Format einer ORF gelesen wurde (RawDecodeService.ReadCameraCrop),
        ''' stand der Schalter zwar an, schnitt aber nichts. Ein solches Rezept zaehlt Zuschnitt, Masken
        ''' und Retusche am ganzen Bild; mit dem Beschnitt saessen sie daneben. Erkannt wird es an
        ''' seinen Massen (SourceWidthPixels, SourceHeightPixels). Ein neues Feld im Rezept braeuchte
        ''' es dafuer auch, machte die Datei aber fuer aeltere Fassungen unlesbar.
        '''
        ''' Verglichen wird bis auf einen gemeinsamen Massstab, weil ein mit Modell hochskaliertes Bild
        ''' sein Rezept im vielfachen Raum speichert (ImageProcessor.ScaleRecipeToSource). Ein Rezept
        ''' ohne Masse bleibt, wie es ist. Der Nutzer kann den Schalter danach selbst setzen; beim
        ''' Speichern stehen dann die beschnittenen Masse darin.</summary>
        Friend Shared Sub KeepFullFrameOfEarlierRecipe(file As String, adjustments As ImageAdjustments)
            If adjustments Is Nothing OrElse Not adjustments.RawCameraAspectCrop Then Return
            If adjustments.SourceWidthPixels <= 0 OrElse adjustments.SourceHeightPixels <= 0 Then Return
            If Not RawDecodeService.HasOlympusRawName(file) Then Return
            Dim cropped = CameraAspectSizeCached(file)
            If cropped.Width <= 0 OrElse cropped.Height <= 0 Then Return
            Dim scale = adjustments.SourceWidthPixels / CDbl(cropped.Width)
            If Math.Abs(adjustments.SourceHeightPixels - cropped.Height * scale) <= CameraAspectSizeTolerance * Math.Max(1.0, scale) Then Return
            adjustments.RawCameraAspectCrop = False
        End Sub

        ''' So viele Bildpunkte darf die Hoehe eines Rezepts vom beschnittenen Bild abweichen. Ein anderes
        ''' Format weicht um hunderte ab.
        Private Const CameraAspectSizeTolerance As Double = 4.0

        ''' <summary>Die auf das Format der Kamera beschnittenen Masse einer ORF, (0, 0) ohne
        ''' abweichendes Format, gemerkt je Datei und Schreibzeit: ein Ordner voller bearbeiteter ORFs
        ''' liest jedes Rezept mehrmals, und jede Frage kostete sonst ein open_file.</summary>
        Private Shared Function CameraAspectSizeCached(file As String) As (Width As Integer, Height As Integer)
            Dim key As String
            Try
                key = file & "|" & IO.File.GetLastWriteTimeUtc(file).Ticks.ToString(Globalization.CultureInfo.InvariantCulture)
            Catch
                Return (0, 0)
            End Try
            Dim known As (Width As Integer, Height As Integer)
            If _cameraAspectSizes.TryGetValue(key, known) Then Return known
            Dim size = RawDecodeService.CameraAspectSizeFor(file)
            known = If(size.HasValue, size.Value, (0, 0))
            If _cameraAspectSizes.Count >= 4096 Then _cameraAspectSizes.Clear()
            _cameraAspectSizes(key) = known
            Return known
        End Function

        ''' <summary>Traegt diese ORF ein anderes Seitenverhaeltnis als ihr Sensor?</summary>
        Friend Shared Function ShowsCameraAspect(file As String) As Boolean
            Return RawDecodeService.HasOlympusRawName(file) AndAlso CameraAspectSizeCached(file).Width > 0
        End Function

        Private Shared ReadOnly _cameraAspectSizes As New ConcurrentDictionary(Of String, (Width As Integer, Height As Integer))(StringComparer.Ordinal)

        ''' <summary>Der Vermerk fuer ein Rezept, das ein Bearbeitungsweg gerade schreibt: weicht es
        ''' von den Startwerten der Datei ab? Streng, die Startwerte sind ja die von jetzt.</summary>
        Public Shared Function IsEditedRecipe(path As String, adjustments As ImageAdjustments) As Boolean
            Return adjustments IsNot Nothing AndAlso
                   adjustments.IsEditedComparedTo(StartValuesFor(path, adjustments.ChdkDevelopmentVersion, withCaptureWhiteBalance:=False))
        End Function

        ''' <summary>Was ein Rezept aus einer fremden Entwicklung (XMP-Beistelldatei, Katalog) von den
        ''' Startwerten einer RAW mitbekommt, wo die fremde Quelle nichts sagt, wie eine RAW ohne
        ''' Rezept:
        ''' - die Rauschschwelle der Schaerfe (ImageAdjustments.SharpenNoiseThreshold) in der
        '''   aktuellen Fassung (SharpenNoiseThresholdModel); die fremde Quelle kennt keine.
        ''' - das Farbrauschen: der Startwert aus den Einstellungen, wenn die Quelle kein
        '''   crs:ColorNoiseReduction traegt; ein Wert von dort bleibt, wie er ist. Beide rechnen in
        '''   der aktuellen Fassung (ImageAdjustments.ColorNoiseModel).
        ''' - die Automatik der Farbsaeume: der Vermerk ImageAdjustments.LensTcaAutoPending, damit
        '''   sie beim ersten Oeffnen misst (crs:ChromaticAberrationR/B werden nicht gelesen).
        ''' - die Belichtungsangabe der Datei (DR-Modus, Tonwertprioritaet, BaselineExposure einer DNG).
        '''   Das Referenzprogramm rechnet sie unter seinem Regler, hier steht sie IM Regler: die
        '''   Belichtung der Quelle kommt auf den Startwert obendrauf, ohne Angabe ist es der
        '''   Startwert (AdjustmentTransfer.RaiseExposureOfImport).
        ''' - die Farbe heller Flaechen in der aktuellen Fassung (ImageAdjustments.HighlightColorVersion).
        ''' Das Rezept entsteht hier neu; ein schon gespeichertes Rezept kommt nie hierher und rechnet
        ''' wie zuvor. PSD und Dateien mit linearem Licht bleiben ohne all das, wie bei
        ''' ForUneditedRaw: die Startwerte gelten Sensordaten nach dem Demosaic, und die Automatik
        ''' misst in der RAW-Stufe, die beide nicht durchlaufen.</summary>
        Private Shared Sub ApplyImportedRecipeStart(look As ImageAdjustments, path As String, sourceXmp As String)
            Dim file = VariantKey.FileOf(path)
            If Not RawPreviewService.IsSupportedRaw(file) OrElse RawDecodeService.IsLinearLightSource(file) Then Return
            look.SharpenNoiseThreshold = ImageAdjustments.UneditedRawSharpenNoiseThreshold
            look.SharpenNoiseThresholdModel = ImageAdjustments.CurrentSharpenNoiseThresholdModel
            If Not CarriesColorNoiseReduction(sourceXmp) Then
                look.ColorNoiseReduction = Math.Max(0, Math.Min(100, AppSettingsService.Load().UneditedRawColorNoise))
            End If
            ' Das Rezept entsteht neu: eine Aufnahme im Crop-Modus und die eingebaute Kamera eines Telefons
            ' gleicht es wie jedes neue ab.
            If CaptureCropService.CropFactor(file) > 0.0 Then
                look.CameraVignettingVersion = ImageAdjustments.CropModeLensVersion
            ElseIf LensDataService.BuiltInMatchingDiffers(file) Then
                look.CameraVignettingVersion = ImageAdjustments.CurrentCameraVignettingVersion
            End If
            ' Das Rezept entsteht neu: seine Farbrauschminderung rechnet in der aktuellen Fassung.
            look.ColorNoiseModel = ImageAdjustments.ColorNoiseModelAfter(0, 0, look.ColorNoiseReduction)
            If look.LensTcaAuto = 0 AndAlso look.LensTcaRed = 0 AndAlso look.LensTcaBlue = 0 Then
                look.LensTcaAuto = ImageAdjustments.LensTcaAutoPending
            End If
            look.HighlightColorVersion = ImageAdjustments.HighlightColorVersionForNewRecipe(file)
            AdjustmentTransfer.RaiseExposureOfImport(look, file, sourceXmp)
        End Sub

        ''' <summary>Der Ausgangslook, in den eine fremde Entwicklung gelesen wird: neutral, mit der
        ''' Fassung der Entwicklung, die ein neues Rezept dieser Datei bekommt
        ''' (ImageAdjustments.ChdkDevelopmentVersion). An ihr haengen Aufnahme-Weisspunkt und
        ''' Belichtungsangabe; sie muss deshalb vor dem Lesen feststehen. Ohne sie gaelte das Rezept
        ''' einer CHDK-DNG beim naechsten Lesen als altes und bekaeme seinen Startwert ein zweites Mal
        ''' (<see cref="LiftChdkDevelopment"/>).</summary>
        Private Shared Function ImportBase(path As String) As ImageAdjustments
            Dim file = VariantKey.FileOf(path)
            Dim base As New ImageAdjustments()
            If RawPreviewService.IsSupportedRaw(file) Then base.ChdkDevelopmentVersion = ImageAdjustments.ChdkDevelopmentVersionForNewRecipe(file)
            Return base
        End Function

        ''' <summary>Traegt der Text einer fremden Entwicklung crs:ColorNoiseReduction (als Attribut
        ''' oder Element)? crs:ColorNoiseReductionDetail und -Smoothness zaehlen nicht.</summary>
        Private Shared Function CarriesColorNoiseReduction(xmpText As String) As Boolean
            If String.IsNullOrEmpty(xmpText) Then Return False
            Return Text.RegularExpressions.Regex.IsMatch(xmpText, "crs:ColorNoiseReduction\s*(=|>)")
        End Function

        ''' <summary>Übernimmt die Entwicklungseinstellungen aus einer XMP-Sidecar
        ''' ("foto.cr2.xmp" oder "foto.xmp") in eine neue .fpxmp - EINMALIG, solange es noch keine gibt.
        '''
        ''' Damit gibt es genau EINEN Ort, an dem crs:-Werte in unser Rezeptformat übersetzt werden: der
        ''' Ordner-Scan, der die Beistelldateien ohnehin schon wegen Bewertung und Stichworten anfasst.
        ''' Editor und Viewer müssen XMP dadurch überhaupt nicht kennen und arbeiten weiter allein auf
        ''' der .fpxmp.
        '''
        ''' Drei Bedingungen, alle nötig: nur für RAW/PSD (eine XMP neben einem JPG wird bewusst nicht
        ''' übernommen: das wäre eine sichtbare Änderung an vielen Bildern auf einmal), nur wenn noch
        ''' keine .fpxmp existiert (ein eigenes Rezept wird NIE überschrieben),
        ''' und nur wenn die Sidecar wirklich Reglerwerte, Retusche, Masken, einen Zuschnitt oder eine
        ''' andere Lage als die Datei trägt. Letzteres ist wichtig: die allermeisten
        ''' XMP-Beistelldateien enthalten nur Katalogdaten, und eine neutrale .fpxmp neben jedes Foto zu
        ''' legen wäre eine Dateiflut ohne jeden Inhalt.</summary>
        Public Shared Function TryImportFromXmpSidecar(rawPath As String) As Boolean
            If String.IsNullOrWhiteSpace(rawPath) OrElse Not IsReadOnlyFormat(rawPath) Then Return False
            If Exists(rawPath) Then Return False
            Try
                Dim xmpPath = XmpSidecarService.FindSidecar(rawPath)
                If String.IsNullOrEmpty(xmpPath) Then Return False
                ' Der RAW-Pfad geht mit: trägt die Sidecar ein absolutes crs:Temperature ohne
                ' crs:AsShotTemperature, holt der Import die Aufnahmetemperatur aus der RAW-Datei
                ' selbst, statt D65 anzunehmen.
                Dim xmpText = File.ReadAllText(xmpPath)
                Dim look = XmpPresetService.LoadLookFromText(xmpText, ImportBase(rawPath), rawPath)
                ' Die Retusche gehoert zu den eigenen Einstellungen des Fotos und kommt nur hier
                ' mit, nie aus einem Preset (siehe XmpRetouchService). Eine Datei, die nur
                ' Staubstellen traegt, ist ebenso bearbeitet wie eine mit Reglern.
                Dim spots = If(look Is Nothing, 0, XmpRetouchService.AddToRecipe(look, xmpText, rawPath))
                ' Ebenso die Masken: ein Verlauf allein ist eine Bearbeitung.
                Dim masks = If(look Is Nothing, 0, XmpMaskService.AddToRecipe(look, xmpText, rawPath))
                If look Is Nothing Then Return False
                ' Und der Zuschnitt, wenn er dem unbearbeiteten Bild etwas nimmt.
                Dim crop = XmpPresetService.LoadPhotoCrop(xmpText)
                ' Nennt die Beistelldatei die Lage, gilt sie auch fuer die Drehung, wie fuer alles andere.
                ' Nur RAW: neben eine PSD legt das Referenzprogramm keine Beistelldatei.
                Dim orientation = If(RawPreviewService.IsSupportedRaw(VariantKey.FileOf(rawPath)), XmpPresetService.LoadPhotoOrientation(xmpText), 0)
                If spots = 0 AndAlso masks = 0 AndAlso Not HasAnyAdjustment(look) AndAlso Not ForeignCropIsEdit(rawPath, crop) Then
                    ' Gedreht und sonst nichts: ein Rezept aus den Startwerten der Datei, wie beim Drehen
                    ' im Betrachter. Haelt der Katalog mehr bereit, kommt es von dort samt seiner Drehung;
                    ' die neue .fpxmp sperrte es sonst fuer immer aus.
                    Dim turnOnly = ForeignTurn(rawPath, orientation)
                    If turnOnly Is Nothing OrElse ForeignCatalogHoldsMore(rawPath) Then Return False
                    Dim turned = StartValuesFor(rawPath)
                    turned.ForeignMasksSkipped = look.ForeignMasksSkipped
                    turned.GeometryOperations.Add(turnOnly)
                    Return TryWrite(rawPath, turned, requireAbsent:=True, edited:=True)
                End If
                ApplyImportedRecipeStart(look, rawPath, xmpText)
                look.GeometryOperations.AddRange(ForeignCropSteps(rawPath, crop, look))
                ' Ohne die Angabe hier wird der Katalog gefragt: mit der neuen .fpxmp ist der Weg ueber
                ' ihn zu. Immer nur eine der beiden Quellen, nie die Drehung doppelt.
                If orientation = 0 Then orientation = If(ForeignCatalogService.Lookup(rawPath)?.Orientation, 0)
                Dim turn = ForeignTurn(rawPath, orientation)
                If turn IsNot Nothing Then look.GeometryOperations.Add(turn)
                ' Nur anlegen, wenn noch immer keine .fpxmp da ist: zwischen der Pruefung oben und
                ' hier kann eine entstanden sein, und ein eigenes Rezept wird NIE ueberschrieben.
                ' Bearbeitet: die Uebernahme laeuft nur, wenn die fremde Datei eine Bearbeitung traegt.
                Return TryWrite(rawPath, look, requireAbsent:=True, edited:=True)
            Catch
                Return False
            End Try
        End Function

        ''' <summary>Dasselbe fuer die Entwicklung aus einem Katalog des Referenzprogramms (ForeignCatalogService):
        ''' EINMALIG in eine neue .fpxmp, nur fuer RAW und PSD ohne eigene, und nur fuer ein Foto, das
        ''' das Referenzprogramm selbst als bearbeitet fuehrt oder das dort gedreht, gespiegelt
        ''' (<see cref="ForeignTurn"/>) oder zugeschnitten wurde (<see cref="ForeignCropSteps"/>);
        ''' ohne Bearbeitung mit den Startwerten der Datei, wie beim Drehen im Betrachter. Ohne die letzte Bedingung bekaeme jedes Foto des
        ''' Katalogs eine .fpxmp, denn auch eine unbearbeitete Entwicklung traegt dort Werte (die
        ''' Vorgaben fuer Schaerfe und Rauschminderung). Die Lua-Tabelle wird vorher in ein XMP mit
        ''' denselben Schluesseln gebracht, uebersetzt wird sie dann vom selben Leser wie eine
        ''' XMP-Beistelldatei. Steht beides da, gewinnt die Beistelldatei: sie wird vorher gefragt.</summary>
        Public Shared Function TryImportFromForeignCatalog(rawPath As String) As Boolean
            If String.IsNullOrWhiteSpace(rawPath) OrElse Not IsReadOnlyFormat(rawPath) Then Return False
            If Exists(rawPath) Then Return False
            Try
                Dim entry = ForeignCatalogService.Lookup(rawPath)
                If entry Is Nothing Then Return False
                Dim xmp = ""
                ' Gerade nicht zu lesen (Katalog offen, Speicher weg): dann auch die Drehung nicht. Sie
                ' legte die .fpxmp an, und Entwicklung oder Zuschnitt kaemen nie mehr.
                If entry.Edited Then
                    xmp = ForeignCatalogService.DevelopAsXmp(entry)
                    If String.IsNullOrEmpty(xmp) Then Return False
                ElseIf Not ForeignCatalogService.TryReadCropOfUnedited(entry, xmp) Then
                    Return False
                End If
                Dim crop = XmpPresetService.LoadPhotoCrop(xmp)
                Dim turn = ForeignTurn(rawPath, entry.Orientation)
                Dim look = If(entry.Edited, ForeignCatalogDevelopment(rawPath, xmp), Nothing)
                If look Is Nothing Then
                    If Not ForeignCropIsEdit(rawPath, crop) Then crop = Nothing
                    If turn Is Nothing AndAlso crop Is Nothing Then Return False
                    look = StartValuesFor(rawPath)
                    ' Ein Zuschnitt kann ueber das Seitenverhaeltnis der Kamera hinausreichen, das dort
                    ' nur ein vorbelegter Zuschnitt ist. Er ersetzt es deshalb.
                    If crop IsNot Nothing Then look.RawCameraAspectCrop = False
                    ' Trug die Entwicklung nur Masken ohne Gegenstueck, nennt das Rezept ihre Zahl:
                    ' mit der .fpxmp wird der Katalog danach nicht mehr gefragt (ForeignMasksLeftOut).
                    If entry.Edited Then look.ForeignMasksSkipped = XmpMaskService.Parse(xmp).Skipped
                End If
                look.GeometryOperations.AddRange(ForeignCropSteps(rawPath, crop, look))
                If turn IsNot Nothing Then look.GeometryOperations.Add(turn)
                Return TryWrite(rawPath, look, requireAbsent:=True, edited:=True)
            Catch ex As Exception
                DiagnosticLogService.LogException("ForeignCatalog.Entwicklung", ex)
                Return False
            End Try
        End Function

        ''' <summary>Die Entwicklung aus dem Katalog als neues Rezept, oder Nothing, wenn sie nichts
        ''' enthaelt, was hier etwas aendert.</summary>
        Private Shared Function ForeignCatalogDevelopment(rawPath As String, xmp As String) As ImageAdjustments
            Dim look = XmpPresetService.LoadLookFromText(xmp, ImportBase(rawPath), rawPath)
            If look Is Nothing Then Return Nothing
            Dim spots = XmpRetouchService.AddToRecipe(look, xmp, rawPath)
            Dim masks = XmpMaskService.AddToRecipe(look, xmp, rawPath)
            If spots = 0 AndAlso masks = 0 AndAlso Not HasAnyAdjustment(look) Then Return Nothing
            ApplyImportedRecipeStart(look, rawPath, xmp)
            Return look
        End Function

        ''' So viel Prozent der Bildkante darf ein Zuschnitt wegnehmen und gilt noch als keiner. Der
        ''' vorbelegte Zuschnitt des Kameraformats trifft unser Bild nur auf wenige Zeilen genau.
        Private Const ForeignCropTolerancePercent As Single = 0.5F

        ''' <summary>Ist der Zuschnitt fuer sich eine Bearbeitung, nimmt er also dem UNBEARBEITETEN Bild
        ''' etwas? Das steht im Seitenverhaeltnis der Kamera; deren vorbelegter Zuschnitt nimmt ihm
        ''' nichts und legt kein Rezept an.</summary>
        Private Shared Function ForeignCropIsEdit(rawPath As String, crop As XmpPresetService.ImportExtras) As Boolean
            If crop Is Nothing Then Return False
            Return ForeignCropSteps(rawPath, crop, New ImageAdjustments With {.RawSensorEdgeCrop = True, .RawCameraAspectCrop = True}).Count > 0
        End Function

        ''' <summary>Der Zuschnitt samt Winkel aus den fremden Einstellungen eines Fotos als
        ''' Geometrieschritte des Rezepts <paramref name="look"/>; leer ohne einen, wenn er dessen Bild
        ''' nichts nimmt oder die Masse der Datei nicht zu lesen sind.
        '''
        ''' DIE REIHENFOLGE: die Felder zaehlen im ungedrehten Sensorbild. Die Drehung der Kamera steckt
        ''' schon in unserem Bild, sie wird hier eingerechnet (XmpPresetService.OrientCrop); eine Drehung
        ''' im Referenzprogramm (<see cref="ForeignTurn"/>) kommt als eigener Schritt DANACH. Retusche
        ''' und Masken liegen im Quellraum vor aller Geometrie und merken von beidem nichts.
        '''
        ''' Kein Decode: Masse und Lage liest open_file, und nur bei einem Foto mit Zuschnitt.</summary>
        Private Shared Function ForeignCropSteps(rawPath As String, crop As XmpPresetService.ImportExtras, look As ImageAdjustments) As List(Of GeometryOperation)
            Dim none As New List(Of GeometryOperation)()
            If crop Is Nothing Then Return none
            Dim file = VariantKey.FileOf(rawPath)
            Dim source = XmpRetouchService.FrameOf(file)
            If source.Width < 2 OrElse source.Height < 2 Then
                DiagnosticLogService.LogAlways("XmpCrop", $"keine Bildmasse, Zuschnitt nicht uebernommen: {Path.GetFileName(file)}")
                Return none
            End If
            Dim width = source.Width, height = source.Height
            Dim frame As (Left As Double, Top As Double, Right As Double, Bottom As Double)? = Nothing
            If RawPreviewService.IsSupportedRaw(file) Then
                Dim edge = RawDecodeService.SensorEdgeCropFor(file, ImageProcessor.LensChoiceFrom(look))
                If edge.HasValue Then
                    width -= edge.Value.Left + edge.Value.Right
                    height -= edge.Value.Top + edge.Value.Bottom
                End If
                frame = RawDecodeService.ShownFrameInReferenceArea(file, look.RawSensorEdgeCrop, look.RawCameraAspectCrop)
            End If
            Dim referenceWidth = CDbl(width), referenceHeight = CDbl(height)
            If frame.HasValue Then
                referenceWidth /= frame.Value.Right - frame.Value.Left
                referenceHeight /= frame.Value.Bottom - frame.Value.Top
            End If
            Dim oriented = XmpPresetService.OrientCrop(crop, source.Flip, referenceWidth, referenceHeight)
            If oriented Is Nothing Then Return none
            Dim steps = XmpPresetService.CropSteps(oriented, frame, width, height)
            ' Zwei Schritte heisst Zuschnitt mit Winkel: der ist immer eine Bearbeitung.
            If steps.Count > 1 Then Return steps
            Dim edges = steps(0).Adjustments
            If edges.CropLeftPercent <= ForeignCropTolerancePercent AndAlso edges.CropTopPercent <= ForeignCropTolerancePercent AndAlso
               edges.CropRightPercent <= ForeignCropTolerancePercent AndAlso edges.CropBottomPercent <= ForeignCropTolerancePercent Then Return none
            Return steps
        End Function

        ''' <summary>Die Vierteldrehung und Spiegelung, die ein Foto im Referenzprogramm bekommen hat, als
        ''' Geometrieschritt; Nothing ohne eine. <paramref name="orientation"/> ist die ENDGUELTIGE Lage aus
        ''' Katalog oder Beistelldatei (EXIF, 0 ohne Angabe), unser Bild steht
        ''' schon in der Lage der Datei: uebernommen wird nur der Unterschied, sonst zaehlte die Drehung
        ''' der Kamera doppelt. Retusche und Masken liegen im Quellraum und wandern mit dem Schritt mit.
        '''
        ''' Gefragt wird das EXIF der Datei, und nur wenn die Quelle davon abweicht, auch LibRaw. Stimmt
        ''' eine der beiden Angaben mit ihr ueberein, wurde nicht gedreht. Widersprechen sie
        ''' einander, ist unklar, von wo aus gedreht wurde; dann bleibt das Foto, wie es ist.</summary>
        Private Shared Function ForeignTurn(rawPath As String, orientation As Integer) As GeometryOperation
            If orientation = 0 Then Return Nothing
            Dim file = VariantKey.FileOf(rawPath)
            Dim current = ImageOrientationService.ReadExifOrientation(file)
            If current = orientation Then Return Nothing
            If RawPreviewService.IsSupportedRaw(file) Then
                Dim facts = RawDecodeService.ReadFileMetadata(file)
                If facts Is Nothing OrElse facts.Flip < 0 OrElse facts.Flip > 7 Then Return Nothing
                ' LibRaws flip als EXIF-Wert: Bit 1 spiegelt die Spalten, Bit 2 die Zeilen, Bit 4
                ' tauscht die Achsen.
                Dim decoded = {1, 2, 4, 3, 5, 8, 6, 7}(facts.Flip)
                If decoded = orientation Then Return Nothing
                If current = 0 Then current = decoded
                If current <> decoded Then
                    DiagnosticLogService.LogAlways("ForeignTurn",
                        $"Lage unklar (EXIF {current}, Decode {decoded}, Quelle {orientation}), Drehung nicht uebernommen: {Path.GetFileName(file)}")
                    Return Nothing
                End If
            ElseIf current = 0 Then
                ' Ohne Angabe steht das Bild so, wie es gespeichert ist.
                current = 1
            End If
            Dim turn = ForeignCatalogService.TurnBetween(current, orientation)
            If turn.Degrees = 0 AndAlso Not turn.Mirrored Then Return Nothing
            Return New GeometryOperation With {
                .Kind = "transform",
                .Adjustments = New ImageAdjustments With {.RotationDegrees = turn.Degrees, .FlipHorizontal = turn.Mirrored}}
        End Function

        ''' <summary>Traegt der Katalog fuer dieses Foto eine Entwicklung oder einen Zuschnitt? Auch dann,
        ''' wenn er sich gerade nicht lesen laesst und es offen ist.</summary>
        Private Shared Function ForeignCatalogHoldsMore(rawPath As String) As Boolean
            Dim entry = ForeignCatalogService.Lookup(rawPath)
            If entry Is Nothing Then Return False
            If entry.Edited Then Return True
            Dim crop = ""
            Return Not ForeignCatalogService.TryReadCropOfUnedited(entry, crop) OrElse crop.Length > 0
        End Function

        ''' <summary>Wie viele Masken der fremden Entwicklung dieser Datei nicht ankamen, fuer die
        ''' Statuszeile des Editors. Ein Rezept, das aus ihr entstand, traegt die Zahl selbst
        ''' (ImageAdjustments.ForeignMasksSkipped). Ohne Begleitdatei wird die Beistelldatei gefragt,
        ''' sonst der schon geladene Katalog: traegt die fremde Entwicklung NUR Masken ohne
        ''' Gegenstueck, entsteht kein Rezept, und der Hinweis fehlte gerade dort, wo gar nichts
        ''' ankam.</summary>
        Public Shared Function ForeignMasksLeftOut(rawPath As String, recipe As ImageAdjustments) As Integer
            If recipe IsNot Nothing AndAlso recipe.ForeignMasksSkipped > 0 Then Return recipe.ForeignMasksSkipped
            If String.IsNullOrWhiteSpace(rawPath) OrElse Not IsReadOnlyFormat(rawPath) OrElse Exists(rawPath) Then Return 0
            Try
                Dim xmpPath = XmpSidecarService.FindSidecar(rawPath)
                If Not String.IsNullOrEmpty(xmpPath) Then
                    Dim count = XmpMaskService.Parse(File.ReadAllText(xmpPath)).Skipped
                    If count > 0 Then Return count
                End If
                Dim entry = ForeignCatalogService.LookupIfLoaded(rawPath)
                If entry Is Nothing OrElse Not entry.Edited Then Return 0
                Return XmpMaskService.Parse(ForeignCatalogService.DevelopAsXmp(entry)).Skipped
            Catch ex As Exception
                DiagnosticLogService.LogException("Sidecar.ForeignMasks", ex)
                Return 0
            End Try
        End Function

        ''' Vergleicht gegen ein frisches ImageAdjustments statt gegen eine handgepflegte Feldliste -
        ''' ein neuer Regler ist damit automatisch dabei und kann nicht vergessen werden.
        Private Shared Function HasAnyAdjustment(look As ImageAdjustments) As Boolean
            Dim neutral As New ImageAdjustments()
            For Each p In ImageAdjustments.PixelAdjustmentProperties()
                If Not Equals(p.GetValue(look), p.GetValue(neutral)) Then Return True
            Next
            Return False
        End Function

        ''' <summary>Was beim Lesen einer .fpxmp herauskam. Fehlend und unlesbar MUESSEN getrennt
        ''' bleiben: nur eine fehlende Datei darf ein Schreiber neu anlegen.</summary>
        Public Enum SidecarReadResult
            Missing
            Read
            ''' Vorhanden, aber nicht verstanden: defektes XML, unbekannte oder neuere Formatversion,
            ''' fehlendes oder unlesbares Rezept, Lesefehler.
            Unreadable
        End Enum

        ''' <summary>Liest das Rezept aus dem Sidecar. Nothing, wenn keiner da ist, die Version
        ''' unbekannt oder die Datei defekt ist - der Editor startet dann wie ohne Sidecar. Wer danach
        ''' SCHREIBEN will, nimmt <see cref="ReadRecipe"/> und unterscheidet die Faelle.</summary>
        Public Shared Function TryRead(rawPath As String) As ImageAdjustments
            Dim developedThumbnail As Boolean
            Return TryReadCore(rawPath, developedThumbnail)
        End Function

        ''' <summary>Wie <see cref="TryRead"/>, sagt aber, ob die Datei fehlt oder nur nicht lesbar ist.</summary>
        Public Shared Function ReadRecipe(rawPath As String, ByRef adjustments As ImageAdjustments) As SidecarReadResult
            Dim developedThumbnail As Boolean
            Dim edited As Boolean? = Nothing
            Dim state = ReadRecipeCore(rawPath, adjustments, developedThumbnail, edited)
            ApplyRulesOnRead(rawPath, adjustments, edited)
            Return state
        End Function

        ''' <summary>DIE STELLE FUER JEDE AUSGABE, die ein Rezept einrechnet (Stapel, Export, Druck,
        ''' Collage, Freigaben, mobile Seite): keine Bearbeitung (Missing), lesbar (Read) oder da, aber
        ''' nicht lesbar (Unreadable). Im letzten Fall wird nichts ausgegeben, sonst ginge das Bild still
        ''' ohne seine Bearbeitung hinaus. Kostet nicht mehr Zugriffe als HasRecipeBeside samt
        ''' <see cref="TryRead"/>.</summary>
        Public Shared Function ReadRecipeBeside(path As String, ByRef adjustments As ImageAdjustments) As SidecarReadResult
            adjustments = Nothing
            If Not IsRecipeFormat(path) Then Return SidecarReadResult.Missing
            Return ReadRecipe(path, adjustments)
        End Function

        ''' <summary>Liegt neben dieser Datei eine Bearbeitung, die sich nicht lesen laesst?</summary>
        Public Shared Function HasUnreadableRecipe(path As String) As Boolean
            If Not IsRecipeFormat(path) Then Return False
            Dim ignored As ImageAdjustments = Nothing
            Return ReadStoredRecipe(path, ignored) = SidecarReadResult.Unreadable
        End Function

        ''' <summary>Ist die Begleitdatei unlesbar, weil eine neuere Fassung sie geschrieben hat? Nur
        ''' fuer den Wortlaut einer Meldung, also erst zu fragen, wenn sie schon als unlesbar gilt.</summary>
        Public Shared Function IsFromNewerVersion(path As String) As Boolean
            Try
                Dim root = XDocument.Load(SidecarPathFor(path)).Root
                Dim version As Integer
                Return root IsNot Nothing AndAlso root.Name = Ns + "recipe" AndAlso
                       Integer.TryParse(root.Attribute("version")?.Value, Globalization.NumberStyles.Integer,
                                        Globalization.CultureInfo.InvariantCulture, version) AndAlso version > FloorFormatVersion
            Catch
                Return False
            End Try
        End Function

        <ThreadStatic> Private Shared _unreadableReads As Integer

        ''' <summary>Wie oft auf DIESEM Faden eine Begleitdatei da, aber nicht lesbar war. Wer etwas
        ''' speichert, das aus einem Rezept entsteht (Kachel, Vorschauspeicher), vergleicht den Stand
        ''' vorher und nachher: so faellt ein Lesefehler tief darunter auf, ohne einen Dateizugriff mehr
        ''' und ohne dass jede Stelle dazwischen ihn weiterreicht.</summary>
        Public Shared ReadOnly Property UnreadableReads As Integer
            Get
                Return _unreadableReads
            End Get
        End Property

        Private Shared Sub NoteUnreadableRead()
            _unreadableReads = If(_unreadableReads = Integer.MaxValue, 0, _unreadableReads + 1)
        End Sub

        ''' <summary>Das Rezept, wie es in der Datei steht, ohne die Regeln beim
        ''' Lesen (<see cref="ApplyRulesOnRead"/>). Fuer Schreiber, die das gelesene Rezept
        ''' zurueckschreiben, ohne dass der Nutzer es bearbeitet hat (Sterne, Stichwoerter,
        ''' Beschreibung), und fuer den Vergleich mit der Platte.</summary>
        Private Shared Function ReadStoredRecipe(rawPath As String, ByRef adjustments As ImageAdjustments) As SidecarReadResult
            Dim developedThumbnail As Boolean
            Return ReadRecipeCore(rawPath, adjustments, developedThumbnail)
        End Function

        Private Shared Function TryReadCore(rawPath As String, ByRef developedThumbnail As Boolean) As ImageAdjustments
            Dim adjustments As ImageAdjustments = Nothing
            Dim edited As Boolean? = Nothing
            ReadRecipeCore(rawPath, adjustments, developedThumbnail, edited)
            ApplyRulesOnRead(rawPath, adjustments, edited)
            Return adjustments
        End Function

        ''' <summary>Gibt es die Datei? Read heisst hier nur "vorhanden".
        '''
        ''' NICHT File.Exists: das sagt auch bei einem Zugriffsfehler False (Netzlaufwerk weg,
        ''' fehlende Rechte am Ordner), und dann sah eine vorhandene Datei wie eine fehlende aus und
        ''' wurde neu angelegt. File.GetAttributes wirft dagegen und sagt mit dem Ausnahmetyp, was
        ''' los ist: Datei oder Ordner nicht gefunden heisst Missing, jeder andere Fehler Unreadable.
        '''
        ''' AUCH KEINE ORDNERAUFZAEHLUNG mit dem Namen als Muster: unter Unix geht die durch den
        ''' ganzen Ordner und filtert erst danach. Ein Stapel ueber tausend Bilder auf einem
        ''' Netzlaufwerk las so tausendmal den ganzen Ordner.
        '''
        ''' Ein ORDNER mit dem Namen der Begleitdatei ist Unreadable: er laesst sich weder lesen
        ''' noch ersetzen, und ihn als "fehlt" zu melden, liesse einen Schreiber gegen ihn laufen.</summary>
        Private Shared Function ProbeSidecar(sidecar As String) As SidecarReadResult
            Try
                Dim attributes = File.GetAttributes(sidecar)
                If (attributes And FileAttributes.Directory) = FileAttributes.Directory Then Return SidecarReadResult.Unreadable
                Return SidecarReadResult.Read
            Catch ex As FileNotFoundException
                Return SidecarReadResult.Missing
            Catch ex As DirectoryNotFoundException
                Return SidecarReadResult.Missing
            Catch
                Return SidecarReadResult.Unreadable
            End Try
        End Function

        Private Shared Function ReadRecipeCore(rawPath As String, ByRef adjustments As ImageAdjustments,
                                               ByRef developedThumbnail As Boolean) As SidecarReadResult
            Dim edited As Boolean? = Nothing
            Return ReadRecipeCore(rawPath, adjustments, developedThumbnail, edited)
        End Function

        Private Shared Function ReadRecipeCore(rawPath As String, ByRef adjustments As ImageAdjustments,
                                               ByRef developedThumbnail As Boolean,
                                               ByRef edited As Boolean?) As SidecarReadResult
            Dim state = ReadRecipeFile(rawPath, adjustments, developedThumbnail, edited)
            If state = SidecarReadResult.Unreadable Then NoteUnreadableRead()
            Return state
        End Function

        Private Shared Function ReadRecipeFile(rawPath As String, ByRef adjustments As ImageAdjustments,
                                               ByRef developedThumbnail As Boolean,
                                               ByRef edited As Boolean?) As SidecarReadResult
            adjustments = Nothing
            developedThumbnail = False
            edited = Nothing
            Dim sidecar = SidecarPathFor(rawPath)
            Select Case ProbeSidecar(sidecar)
                Case SidecarReadResult.Missing
                    Return SidecarReadResult.Missing
                Case SidecarReadResult.Unreadable
                    Return SidecarReadResult.Unreadable
            End Select
            Try
                Dim doc = XDocument.Load(sidecar)
                Dim root = doc.Root
                If root Is Nothing OrElse root.Name <> Ns + "recipe" Then Return SidecarReadResult.Unreadable
                developedThumbnail = String.Equals(root.Attribute(DevelopedThumbnailAttribute)?.Value, "true",
                                                   StringComparison.OrdinalIgnoreCase)
                Dim editedValue = root.Attribute(EditedAttribute)?.Value
                If editedValue IsNot Nothing Then edited = String.Equals(editedValue, "true", StringComparison.OrdinalIgnoreCase)
                Dim version As Integer
                If Not Integer.TryParse(root.Attribute("version")?.Value, Globalization.NumberStyles.Integer,
                                        Globalization.CultureInfo.InvariantCulture, version) Then
                    Return SidecarReadResult.Unreadable
                End If
                If version < 1 OrElse version > FloorFormatVersion Then Return SidecarReadResult.Unreadable
                ' Ein Variantsblock, den wir nicht verstehen, macht die ganze Datei unlesbar: sonst
                ' schriebe der naechste Schreiber sie ohne ihn zurueck.
                Dim ignoredVariants As VariantSet = Nothing
                If Not TryParseVariants(root, ignoredVariants) Then Return SidecarReadResult.Unreadable
                Dim adjustmentsNode = root.Element(Ns + "adjustments")
                If adjustmentsNode Is Nothing Then Return SidecarReadResult.Unreadable
                Dim variantId As String = Nothing
                Dim file = VariantKey.Split(rawPath, variantId)
                Dim json = adjustmentsNode.Value
                If variantId.Length > 0 Then
                    ' Gemeint ist eine zusaetzliche Variante: ihr Rezept, ihr Vermerk. Gibt es sie
                    ' nicht (mehr), ist das fuer einen Schreiber "nicht anfassen" und fuer einen
                    ' Leser "kein Rezept".
                    Dim entry = ignoredVariants?.Find(variantId)
                    If entry Is Nothing Then Return SidecarReadResult.Unreadable
                    json = entry.Json
                    edited = entry.Edited
                    developedThumbnail = True
                End If
                adjustments = FpxService.DeserializeAdjustments(json)
                ' Ein Entrauschen aus der Zeit der 8-Bit-Modelle geht bei einer RAW in die RAW-Stufe.
                DenoiseModelService.MigrateLegacyRecipe(adjustments, file)
                MarkHdrStillOnRead(rawPath, adjustments, edited)
                Return If(adjustments Is Nothing, SidecarReadResult.Unreadable, SidecarReadResult.Read)
            Catch
                adjustments = Nothing
                Return SidecarReadResult.Unreadable
            End Try
        End Function

        ' ---------------------------------------------------------------- Titel und Beschreibung

        ''' <summary>Die Elementnamen der beschreibenden Felder im Block "description". Eigene Namen,
        ''' nicht die von XMP: die Datei ist unser Format, und die Felder stehen flach.</summary>
        Private Shared Function DescriptionElementName(field As ImageDescriptionField) As String
            Select Case field
                Case ImageDescriptionField.Title : Return "title"
                Case ImageDescriptionField.Headline : Return "headline"
                Case ImageDescriptionField.Description : Return "text"
                Case ImageDescriptionField.Creator : Return "creator"
                Case Else : Return "credit"
            End Select
        End Function

        ''' <summary>Das Attribut am Block "description" mit den Namen der geleerten Felder
        ''' (ImageDescription.IsCleared), mit Leerzeichen getrennt.</summary>
        Private Const ClearedFieldsAttribute As String = "cleared"

        ''' <summary>Der Block "description" mit den belegten Feldern und dem Vermerk der geleerten;
        ''' Nothing ohne beides, dann fehlt der Block ganz. Ohne neue Formatversion: aeltere Fassungen lesen ihn nicht
        ''' und schreiben ihn beim naechsten Speichern nicht mit, lehnen die Datei aber nicht ab.</summary>
        Private Shared Function DescriptionNode(description As ImageDescription) As XElement
            If description Is Nothing Then Return Nothing
            Dim cleared = ImageDescription.AllFields.Where(Function(f) description.IsCleared(f)).ToList()
            If description.IsEmpty AndAlso cleared.Count = 0 Then Return Nothing
            Dim node = New XElement(Ns + "description")
            If cleared.Count > 0 Then node.SetAttributeValue(ClearedFieldsAttribute, String.Join(" ", cleared))
            For Each field In ImageDescription.AllFields
                Dim value = description.GetValue(field)
                If value.Length > 0 Then node.Add(New XElement(Ns + DescriptionElementName(field), value))
            Next
            Return node
        End Function

        ''' <summary>Titel, Ueberschrift, Beschreibung, Urheber und Quellenangabe aus der .fpxmp;
        ''' Nothing ohne Datei, ohne Block oder bei einer unlesbaren Datei.
        '''
        ''' WARUM HIER: bei RAW und PSD ist die .fpxmp der eigene, dauerhafte Ort neben dem Bild, wie
        ''' fuer Sterne und Stichwoerter. Ein Titel, der nur in der Katalogspalte stuende, waere beim
        ''' naechsten Einlesen weg, denn dort steht nur die Abschrift der Datei. Gelesen wird sie vor der
        ''' XMP-Beistelldatei (ImageDescriptionService.FromExifData); der Dialog schreibt in beide.</summary>
        Public Shared Function TryReadDescription(rawPath As String) As ImageDescription
            Try
                If String.IsNullOrWhiteSpace(rawPath) OrElse Not IsReadOnlyFormat(rawPath) Then Return Nothing
                Dim sidecar = SidecarPathFor(rawPath)
                If Not File.Exists(sidecar) Then Return Nothing
                Return DescriptionFromRoot(XDocument.Load(sidecar).Root)
            Catch
                Return Nothing
            End Try
        End Function

        Private Shared Function DescriptionFromRoot(root As XElement) As ImageDescription
            If root Is Nothing OrElse root.Name <> Ns + "recipe" Then Return Nothing
            Dim node = root.Element(Ns + "description")
            If node Is Nothing Then Return Nothing
            Dim result As New ImageDescription()
            For Each field In ImageDescription.AllFields
                Dim element = node.Element(Ns + DescriptionElementName(field))
                If element IsNot Nothing Then result.SetValue(field, ImageDescriptionService.NormalizeValue(field, element.Value))
            Next
            For Each field In ImageDescriptionService.ParseFieldNames(node.Attribute(ClearedFieldsAttribute)?.Value)
                result.SetCleared(field, True)
            Next
            Return result
        End Function

        ''' <summary>Setzt die genannten Felder in der .fpxmp, die uebrigen bleiben; ein leerer Wert
        ''' entfernt das Feld. Rezept und Katalogblock bleiben, wie sie sind. Fehlt die Datei, entsteht
        ''' sie wie bei einer Katalogaenderung mit neutralem Rezept; eine unlesbare bleibt unangetastet
        ''' (False).</summary>
        ''' <param name="noteCleared">Der Anwender hat die Felder ohne Wert selbst geleert: das wird
        ''' vermerkt, sonst kaeme der Wert aus der RAW oder aus einem fremden Katalog zurueck. Ein
        ''' Vermerk von frueher bleibt in jedem Fall, bis das Feld wieder einen Wert bekommt.</param>
        Public Shared Function TryWriteDescription(rawPath As String,
                                                   changes As IReadOnlyDictionary(Of ImageDescriptionField, String),
                                                   Optional noteCleared As Boolean = False) As Boolean
            If String.IsNullOrWhiteSpace(rawPath) OrElse Not IsReadOnlyFormat(rawPath) OrElse changes Is Nothing Then Return False
            ' Titel und Beschreibung gehoeren der Aufnahme, nicht einer Variante.
            rawPath = VariantKey.FileOf(rawPath)
            Dim held = CatalogFileBatch.Reserve(rawPath)
            Try
                SyncLock _writeLock
                    Using crossLock = LockAcrossProcesses(rawPath)
                        If crossLock Is Nothing Then Return False
                        Dim adjustments As ImageAdjustments = Nothing
                        Dim state = ReadStoredRecipe(rawPath, adjustments)
                        If state = SidecarReadResult.Unreadable Then Return False
                        If state = SidecarReadResult.Missing Then adjustments = New ImageAdjustments()
                        Dim merged = If(TryReadDescription(rawPath), New ImageDescription())
                        For Each pair In changes
                            Dim value = ImageDescriptionService.NormalizeValue(pair.Key, pair.Value)
                            merged.SetValue(pair.Key, value)
                            If value.Length > 0 Then
                                merged.SetCleared(pair.Key, False)
                            ElseIf noteCleared Then
                                merged.SetCleared(pair.Key, True)
                            End If
                        Next
                        Dim catalog = LibraryService.Instance.GetSidecarCatalogDataForWrite(rawPath)
                        ' Ein leerer Block muss ausdruecklich als leer hinein, sonst behielte TryWriteCore
                        ' den alten aus der Datei.
                        Return TryWriteCore(rawPath, adjustments, catalog, Nothing, Nothing,
                                            requireAbsent:=state = SidecarReadResult.Missing,
                                            description:=merged)
                    End Using
                End SyncLock
            Catch ex As Exception
                DiagnosticLogService.LogException("Sidecar.WriteDescription", ex)
                Return False
            Finally
                held.Dispose()
            End Try
        End Function

        ''' <summary>Titel und Co. aus einem Katalog des Referenzprogramms (ForeignCatalogService.DescriptionFor)
        ''' in die .fpxmp, nur fuer RAW und PSD und nur in Felder, die an der Datei noch leer sind
        ''' (.fpxmp, XMP-Beistelldatei und Eingebettetes zusammen). Andere Formate bekommen nichts:
        ''' ein Katalogimport schreibt keine Bilddatei um und legt keine XMP an.</summary>
        Public Shared Function TryImportDescriptionFromForeignCatalog(rawPath As String) As Boolean
            If String.IsNullOrWhiteSpace(rawPath) OrElse Not IsReadOnlyFormat(rawPath) Then Return False
            Try
                Dim entry = ForeignCatalogService.Lookup(rawPath)
                If entry Is Nothing Then Return False
                Return ImportDescriptionIntoEmptyFields(rawPath, ForeignCatalogService.DescriptionFor(entry))
            Catch ex As Exception
                DiagnosticLogService.LogException("ForeignCatalog.Beschreibung", ex)
                Return False
            End Try
        End Function

        ''' <summary>Titel, Beschreibung und Urheber aus der .rrdata eines anderen Entwicklers
        ''' (RrdataSidecarService.ReadDescription) in die .fpxmp, mit derselben Regel wie aus dem
        ''' Katalog des Referenzprogramms: nur RAW und PSD, nur in Felder, die an der Datei noch leer
        ''' sind. Der Aufrufer fragt den Katalog vorher, er geht vor. In die .rrdata wird nie
        ''' geschrieben.</summary>
        Public Shared Function TryImportDescriptionFromRrdata(rawPath As String) As Boolean
            If String.IsNullOrWhiteSpace(rawPath) OrElse Not IsReadOnlyFormat(rawPath) Then Return False
            Try
                Return ImportDescriptionIntoEmptyFields(rawPath, RrdataSidecarService.ReadDescription(rawPath))
            Catch ex As Exception
                DiagnosticLogService.LogException("Rrdata.Beschreibung", ex)
                Return False
            End Try
        End Function

        ''' <summary>Schreibt die Felder aus <paramref name="incoming"/> in die .fpxmp, die an der Datei
        ''' (.fpxmp, XMP-Beistelldatei und Eingebettetes zusammen) noch leer sind und die der Anwender
        ''' nicht selbst geleert hat. True, wenn etwas dazukam.</summary>
        Private Shared Function ImportDescriptionIntoEmptyFields(rawPath As String, incoming As ImageDescription) As Boolean
            If incoming Is Nothing OrElse incoming.IsEmpty Then Return False
            Try
                Dim current = ImageDescriptionService.Read(rawPath)
                Dim changes As New Dictionary(Of ImageDescriptionField, String)()
                For Each field In ImageDescription.AllFields
                    If current.GetValue(field).Length = 0 AndAlso Not current.IsCleared(field) AndAlso incoming.GetValue(field).Length > 0 Then
                        changes(field) = incoming.GetValue(field)
                    End If
                Next
                If changes.Count = 0 Then Return False
                If Not TryWriteDescription(rawPath, changes) Then Return False
                ExifService.Invalidate(rawPath)
                Return True
            Catch ex As Exception
                DiagnosticLogService.LogException("Sidecar.ImportDescription", ex)
                Return False
            End Try
        End Function

        ''' <summary>Das Format der Zeiten im Block: Uhrzeit vor Ort, ohne Zone (die steht daneben).</summary>
        Private Const ImportedTimeFormat As String = "yyyy-MM-ddTHH:mm:ss"

        ''' <summary>Der Block mit dem, was aus dem Katalog des Referenzprogramms uebernommen wurde
        ''' (Copyright, Ort, eine dort geaenderte Aufnahmezeit), oder Nothing ohne Werte. Eine ABSCHRIFT
        ''' jenes Katalogs, keine eigene Angabe: gelesen wird er nach Datei und XMP-Beistelldatei
        ''' (ExifService.ApplyImportedMetadata), der Dialog schreibt nie hinein.</summary>
        Private Shared Function ImportedNode(value As ForeignCatalogService.ImportedMetadata) As XElement
            If value Is Nothing OrElse value.IsEmpty Then Return Nothing
            Dim invariant = Globalization.CultureInfo.InvariantCulture
            Dim node = New XElement(Ns + "imported", New XAttribute("source", "lrcat"))
            If value.Copyright.Length > 0 Then node.Add(New XElement(Ns + "copyright", value.Copyright))
            If value.HasCoordinates Then
                node.Add(New XElement(Ns + "latitude", value.Latitude.Value.ToString("R", invariant)))
                node.Add(New XElement(Ns + "longitude", value.Longitude.Value.ToString("R", invariant)))
            End If
            If value.City.Length > 0 Then node.Add(New XElement(Ns + "city", value.City))
            If value.Country.Length > 0 Then node.Add(New XElement(Ns + "country", value.Country))
            If value.HasEditedCaptureTime Then
                node.Add(New XElement(Ns + "captureTime", value.CaptureTime.Value.ToString(ImportedTimeFormat, invariant)))
                node.Add(New XElement(Ns + "originalCaptureTime", value.OriginalCaptureTime.Value.ToString(ImportedTimeFormat, invariant)))
                If value.CaptureOffset.Length > 0 Then node.Add(New XElement(Ns + "captureOffset", value.CaptureOffset))
            End If
            Return node
        End Function

        ''' <summary>Was aus dem Katalog des Referenzprogramms uebernommen wurde, aus der .fpxmp; Nothing
        ''' ohne Datei, ohne Block oder bei einer unlesbaren Datei.
        '''
        ''' WARUM HIER: bei RAW und PSD bleibt es so erhalten, auch wenn der fremde Katalog spaeter
        ''' nicht mehr eingestellt ist oder fehlt. Andere Formate bekommen keinen Block; dort legt
        ''' ExifService die Werte beim Lesen aus dem Katalog selbst dazu.</summary>
        Public Shared Function TryReadImported(rawPath As String) As ForeignCatalogService.ImportedMetadata
            Try
                If String.IsNullOrWhiteSpace(rawPath) OrElse Not IsReadOnlyFormat(rawPath) Then Return Nothing
                Dim sidecar = SidecarPathFor(rawPath)
                If Not File.Exists(sidecar) Then Return Nothing
                Return ImportedFromRoot(XDocument.Load(sidecar).Root)
            Catch
                Return Nothing
            End Try
        End Function

        Private Shared Function ImportedFromRoot(root As XElement) As ForeignCatalogService.ImportedMetadata
            Try
                If root Is Nothing OrElse root.Name <> Ns + "recipe" Then Return Nothing
                Dim node = root.Element(Ns + "imported")
                If node Is Nothing Then Return Nothing
                Dim invariant = Globalization.CultureInfo.InvariantCulture
                Dim result As New ForeignCatalogService.ImportedMetadata With {
                    .Copyright = If(node.Element(Ns + "copyright")?.Value, "").Trim(),
                    .City = If(node.Element(Ns + "city")?.Value, "").Trim(),
                    .Country = If(node.Element(Ns + "country")?.Value, "").Trim()}
                Dim captured, original As DateTime
                If DateTime.TryParseExact(node.Element(Ns + "captureTime")?.Value, ImportedTimeFormat, invariant, Globalization.DateTimeStyles.None, captured) AndAlso
                   DateTime.TryParseExact(node.Element(Ns + "originalCaptureTime")?.Value, ImportedTimeFormat, invariant, Globalization.DateTimeStyles.None, original) Then
                    result.CaptureTime = captured
                    result.OriginalCaptureTime = original
                    result.CaptureOffset = ExifService.NormalizeOffset(node.Element(Ns + "captureOffset")?.Value)
                End If
                Dim latitude, longitude As Double
                If Double.TryParse(node.Element(Ns + "latitude")?.Value, Globalization.NumberStyles.Float, invariant, latitude) AndAlso
                   Double.TryParse(node.Element(Ns + "longitude")?.Value, Globalization.NumberStyles.Float, invariant, longitude) AndAlso
                   Math.Abs(latitude) <= 90 AndAlso Math.Abs(longitude) <= 180 Then
                    result.Latitude = latitude
                    result.Longitude = longitude
                End If
                Return If(result.IsEmpty, Nothing, result)
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Copyright, Ort und eine geaenderte Aufnahmezeit aus dem Katalog des
        ''' Referenzprogramms in die .fpxmp, nur fuer RAW und PSD. Der Block ist eine Abschrift: er wird
        ''' ERSETZT, sobald der Katalog etwas anderes sagt, damit eine spaetere Aenderung dort ankommt.
        ''' Ob ein Wert gilt, entscheidet erst das Lesen (Datei und XMP-Beistelldatei gehen vor, die
        ''' Zeit nach ForeignCatalogService.EditedCaptureTime), deshalb wird hier nichts gegen die Datei
        ''' abgeglichen. Sagt der Katalog nichts (mehr), bleibt ein vorhandener Block stehen.
        ''' Fehlt die .fpxmp, entsteht sie wie beim Titel mit neutralem Rezept.</summary>
        Public Shared Function TryImportMetadataFromForeignCatalog(rawPath As String) As Boolean
            If String.IsNullOrWhiteSpace(rawPath) OrElse Not IsReadOnlyFormat(rawPath) Then Return False
            rawPath = VariantKey.FileOf(rawPath)
            Dim held = CatalogFileBatch.Reserve(rawPath)
            Try
                Dim entry = ForeignCatalogService.Lookup(rawPath)
                If entry Is Nothing Then Return False
                Dim incoming = ForeignCatalogService.ImportedMetadataFor(entry)
                If incoming Is Nothing OrElse incoming.IsEmpty Then Return False
                If incoming.SameAs(TryReadImported(rawPath)) Then Return False
                SyncLock _writeLock
                    Using crossLock = LockAcrossProcesses(rawPath)
                        If crossLock Is Nothing Then Return False
                        Dim adjustments As ImageAdjustments = Nothing
                        Dim state = ReadStoredRecipe(rawPath, adjustments)
                        If state = SidecarReadResult.Unreadable Then Return False
                        If state = SidecarReadResult.Missing Then adjustments = New ImageAdjustments()
                        Dim catalog = LibraryService.Instance.GetSidecarCatalogDataForWrite(rawPath)
                        If Not TryWriteCore(rawPath, adjustments, catalog, Nothing, Nothing,
                                            requireAbsent:=state = SidecarReadResult.Missing,
                                            imported:=incoming) Then Return False
                    End Using
                End SyncLock
                ExifService.Invalidate(rawPath)
                Return True
            Catch ex As Exception
                DiagnosticLogService.LogException("ForeignCatalog.Ort", ex)
                Return False
            Finally
                held.Dispose()
            End Try
        End Function

        ''' <summary>Liest nur den Katalogblock. Nothing bedeutet: keine Sidecar, alte Version-1-Datei
        ''' ohne Katalogdaten oder defekte Datei. Ein vorhandener Block liefert auch bewusst leere
        ''' Werte (Rating 0, Favorit False, keine Stichwoerter).</summary>
        Public Shared Function TryReadCatalog(rawPath As String) As RawSidecarCatalogData
            Try
                Dim sidecar = SidecarPathFor(rawPath)
                If Not File.Exists(sidecar) Then Return Nothing
                Return CatalogFromRoot(XDocument.Load(sidecar).Root, rawPath)
            Catch
                Return Nothing
            End Try
        End Function

        ''' <summary>Der Katalogblock des Schluessels aus einem schon gelesenen Dokument, nach den
        ''' Regeln von <see cref="TryReadCatalog"/>. Die Formatversion wird ohne Umwandlung gelesen:
        ''' eine Zahl jenseits von Integer oder ein Wort darin heisst "nicht verstanden", kein
        ''' Ueberlauf.</summary>
        Private Shared Function CatalogFromRoot(root As XElement, rawPath As String) As RawSidecarCatalogData
            Try
                If root Is Nothing OrElse root.Name <> Ns + "recipe" Then Return Nothing
                Dim invariant = Globalization.CultureInfo.InvariantCulture
                Dim version As Integer
                If Not Integer.TryParse(root.Attribute("version")?.Value, Globalization.NumberStyles.Integer, invariant, version) Then Return Nothing
                If version < 1 OrElse version > FloorFormatVersion Then Return Nothing
                Dim catalogNode = root.Element(Ns + "catalog")
                Dim variantId = VariantKey.IdOf(rawPath)
                If variantId.Length > 0 Then
                    Dim variants As VariantSet = Nothing
                    If Not TryParseVariants(root, variants) OrElse variants Is Nothing Then Return Nothing
                    catalogNode = variants.Find(variantId)?.Catalog
                End If
                If catalogNode Is Nothing Then Return Nothing

                Dim result As New RawSidecarCatalogData()
                Dim ratingNode = catalogNode.Element(Ns + "rating")
                Dim rating As Integer
                If ratingNode IsNot Nothing AndAlso Integer.TryParse(ratingNode.Value, Globalization.NumberStyles.Integer, invariant, rating) Then
                    result.Rating = Math.Max(0, Math.Min(5, rating))
                End If
                Dim favoriteNode = catalogNode.Element(Ns + "favorite")
                Dim favorite As Boolean
                If favoriteNode IsNot Nothing AndAlso Boolean.TryParse(favoriteNode.Value, favorite) Then
                    result.IsFavorite = favorite
                End If
                Dim colorLabelNode = catalogNode.Element(Ns + "colorLabel")
                If colorLabelNode IsNot Nothing Then result.ColorLabel = colorLabelNode.Value.Trim()
                Dim pickNode = catalogNode.Element(Ns + "pick")
                Dim pick As Integer
                If pickNode IsNot Nothing AndAlso Integer.TryParse(pickNode.Value, Globalization.NumberStyles.Integer, invariant, pick) Then
                    result.PickState = LibraryService.NormalizePickState(pick)
                End If
                Dim keywordsNode = catalogNode.Element(Ns + "keywords")
                If keywordsNode IsNot Nothing Then
                    result.HasKeywords = True
                    result.Keywords = NormalizeKeywords(keywordsNode.Elements(Ns + "keyword").Select(Function(node) node.Value))
                End If
                Return result
            Catch
                Return Nothing
            End Try
        End Function

    End Class

End Namespace
