Namespace Zoo

    Public Interface INamed
        ReadOnly Property DisplayName As String
        Function Describe() As String
    End Interface

    Public Class Keeper
        Implements INamed

        Private ReadOnly _id As Integer = NextId()               ' field "= ..." initializer -> CALLS Keeper._id -> NextId()
        Private _name As String = "keeper"

        Public ReadOnly Property DisplayName As String Implements INamed.DisplayName
            Get
                Return _name.Trim()                              ' getter body -> CALLS DisplayName -> String.Trim()
            End Get
        End Property

        Public Property Name As String
            Get
                Return _name
            End Get
            Set(value As String)
                _name = Normalize(value)                         ' setter body -> CALLS Name -> Normalize(String)
            End Set
        End Property

        Public Property Badge As String = MakeBadge()            ' auto-property "= ..." initializer

        ' Different name than the interface member: IMPLEMENTS must follow the
        ' Implements clause, not the name.
        Public Function Summary() As String Implements INamed.Describe
            Return DisplayName
        End Function

        Private Shared Function NextId() As Integer
            Return 1
        End Function

        Private Shared Function MakeBadge() As String
            Return "K"
        End Function

        Private Shared Function Normalize(value As String) As String
            Return value.ToLowerInvariant()
        End Function
    End Class

    ' Inherits Keeper's INamed implementation: must not produce duplicate edges.
    Public Class HeadKeeper
        Inherits Keeper
    End Class

End Namespace
