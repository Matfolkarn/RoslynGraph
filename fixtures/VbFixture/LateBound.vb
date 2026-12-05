Option Strict Off

Namespace Zoo

    Public Class LateBound
        Public Sub Poke(target As Object)
            target.Speak()                        ' late-bound: no symbol -> no CALLS edge
            Helper()                              ' still a normal early-bound call
        End Sub

        Private Sub Helper()
        End Sub
    End Class

End Namespace
