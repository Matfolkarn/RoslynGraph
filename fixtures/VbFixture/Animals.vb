Imports System.Collections.Generic

Namespace Zoo

    Public Interface IFeedable
        Sub Feed(amount As Integer)
    End Interface

    Public MustInherit Class Animal
        Implements IFeedable

        Protected ReadOnly Name As String

        Protected Sub New(name As String)
            Me.Name = name
        End Sub

        Public MustOverride Function Speak() As String

        Public Sub Feed(amount As Integer) Implements IFeedable.Feed
            Log("fed " & amount)               ' call with parentheses
        End Sub

        Protected Sub Log(message As String)
            Console.WriteLine(message)          ' call into the BCL -> external stub
        End Sub
    End Class

    Public Class Dog
        Inherits Animal

        Private ReadOnly _tricks As New List(Of String)   ' "As New" field -> REFERENCES List(Of T)

        Public Event Barked As EventHandler

        Public Sub New()
            MyBase.New("dog")                   ' base constructor chain -> CALLS Animal.New(String)
        End Sub

        Public Sub New(name As String, trick As Trick)
            Me.New()                            ' constructor chain -> CALLS Dog.New()
            Learn(trick)
        End Sub

        Public Overrides Function Speak() As String
            RaiseEvent Barked(Me, EventArgs.Empty)  ' event raise -> no CALLS edge
            Return "Woof"
        End Function

        Public Sub Learn(trick As Trick)
            _tricks.Add(trick.Name)             ' generic method -> CALLS List(Of T).Add(T)
        End Sub

        Public Function Perform() As String
            Dim first = _tricks(0)              ' default property (indexer), not a method call
            Dim counts(2) As Integer
            Dim c = counts(1)                   ' array index, not a call
            Return Speak                        ' parenless call -> CALLS Dog.Speak()
        End Function

        Public Function Shout() As String
            Return Speak().Shouted()            ' extension method -> CALLS TextExtensions.Shouted(String)
        End Function
    End Class

End Namespace
