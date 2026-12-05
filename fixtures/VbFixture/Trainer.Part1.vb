Namespace Zoo

    ' Partial class split across two files: Train lives here, Reward in Part2.
    Partial Public Class Trainer
        Public Function Train(dog As Dog) As Trick
            Dim t As New Trick()                  ' "As New" local -> CALLS Trick.New()
            t.Name = "sit"
            dog.Learn(t)
            Reward(dog)                           ' call into the other partial file
            Return t
        End Function
    End Class

End Namespace
