Namespace Zoo

    Partial Public Class Trainer
        Public Sub Reward(dog As Dog)
            AddHandler dog.Barked, AddressOf OnBark   ' event wiring -> no CALLS edge
            dog.Feed(1)
            Dim noise = dog.Speak                 ' parenless call on a member access
        End Sub

        Private Sub OnBark(sender As Object, e As EventArgs)
        End Sub
    End Class

End Namespace
