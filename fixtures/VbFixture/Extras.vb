Imports System.Collections.Generic
Imports System.Runtime.InteropServices

Namespace Zoo

    ' --- Declare (P/Invoke): a node, with parameter REFERENCES.
    Public Module NativeMethods
        Public Declare Function GetTickCount Lib "kernel32" () As Integer
        Public Declare Auto Function MessageBox Lib "user32" (hWnd As IntPtr, text As String, caption As String, type As UInteger) As Integer

        Public Function Uptime() As Integer
            Return GetTickCount()                                ' CALLS Uptime -> GetTickCount (Declare)
        End Function
    End Module

    ' --- User-defined operators and conversions.
    Public Structure Weight
        Public ReadOnly Kilos As Decimal

        Public Sub New(kilos As Decimal)
            Me.Kilos = kilos
        End Sub

        Public Shared Operator +(a As Weight, b As Weight) As Weight
            Return New Weight(a.Kilos + b.Kilos)
        End Operator

        Public Shared Widening Operator CType(w As Weight) As Decimal
            Return w.Kilos
        End Operator
    End Structure

    Public Module Scale
        Public Function Total(a As Weight, b As Weight) As Decimal
            Dim sum = a + b                                      ' CALLS Weight.op_Addition
            Dim value As Decimal = sum                           ' CALLS Weight.op_Implicit (widening)
            Return value
        End Function
    End Module

    ' --- Custom Event accessors.
    Public Class Feeder
        Private ReadOnly _handlers As New List(Of EventHandler)

        Public Custom Event Fed As EventHandler
            AddHandler(value As EventHandler)
                Track(value)                                     ' CALLS Fed -> Track(EventHandler)
            End AddHandler
            RemoveHandler(value As EventHandler)
                _handlers.Remove(value)
            End RemoveHandler
            RaiseEvent(sender As Object, e As EventArgs)
            End RaiseEvent
        End Event

        Private Sub Track(handler As EventHandler)
            _handlers.Add(handler)
        End Sub

        ' --- REFERENCES through generic arguments and arrays.
        Public Function Recent() As List(Of Trick)               ' REFERENCES List(Of T) and Trick
            Return New List(Of Trick)()
        End Function

        Public Function Pens() As Dog()                          ' REFERENCES Dog (array element)
            Return Array.Empty(Of Dog)()
        End Function
    End Class

End Namespace
