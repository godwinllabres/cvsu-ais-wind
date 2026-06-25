using System.Globalization;
using CvSU.Ais.Domain.Disbursement;

namespace CvSU.Ais.Desktop.Converters;

/// <summary>Maps a DV workflow status to its badge colour, so status renders as a coloured
/// pill (parity with the web's StatusBadge) instead of plain text.</summary>
public sealed class StatusToColorConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var hex = value is DvWorkflowStatus s
            ? s switch
            {
                DvWorkflowStatus.Draft => "#94A3B8",
                DvWorkflowStatus.IaAuditRequired => "#F59E0B",
                DvWorkflowStatus.Submitted => "#3B82F6",
                DvWorkflowStatus.Approved => "#6366F1",
                DvWorkflowStatus.ApprovedForPayment => "#8B5CF6",
                DvWorkflowStatus.Posted => "#0EA5E9",
                DvWorkflowStatus.Released => "#10B981",
                DvWorkflowStatus.Closed => "#334155",
                _ => "#64748B",
            }
            : "#64748B";
        return Color.FromArgb(hex);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
