Imports System.Runtime.CompilerServices

Namespace Zoo

    Public Module TextExtensions
        <Extension>
        Public Function Shouted(text As String) As String
            Return text.ToUpperInvariant() & "!"
        End Function
    End Module

End Namespace
