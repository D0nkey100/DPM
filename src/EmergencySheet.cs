using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Dpm;

/// <summary>
/// A one-page sheet for the drawer: the recovery key and how to get back into the vault with it.
/// It goes straight to the printer. Nothing is written to disk by DPM, because a file with the
/// recovery key on this PC would undo the whole point of the key drive.
/// </summary>
public static class EmergencySheet
{
    public static FlowDocument Build(string recoveryKey, Guid vaultId, string keyPath, int accounts)
    {
        var mono = new FontFamily("Consolas, Courier New");
        var doc = new FlowDocument
        {
            FontFamily = new FontFamily("Segoe UI, Arial"), FontSize = 12, Foreground = Brushes.Black, Background = Brushes.White,
            PagePadding = new Thickness(60), ColumnWidth = double.PositiveInfinity,
        };
        Paragraph P(string text, double size = 12, bool bold = false, double below = 8) =>
            new(new Run(text)) { FontSize = size, FontWeight = bold ? FontWeights.Bold : FontWeights.Normal, Margin = new Thickness(0, 0, 0, below) };

        doc.Blocks.Add(P("DPM password vault - emergency sheet", 22, true, 4));
        doc.Blocks.Add(P($"Printed {DateTime.Now:yyyy-MM-dd}.  Vault id ends in {vaultId.ToString("N")[^6..]}.  {accounts} account(s) at the time.", 10, false, 18));

        doc.Blocks.Add(P("Recovery key", 14, true, 4));
        // Four groups per line, large, so it can be typed back in without mistakes.
        string[] groups = recoveryKey.Split('-');
        var key = new Paragraph { FontFamily = mono, FontSize = 20, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 6), LineHeight = 30 };
        for (int i = 0; i < groups.Length; i += 4)
        {
            key.Inlines.Add(new Run(string.Join("  ", groups.Skip(i).Take(4))));
            if (i + 4 < groups.Length) key.Inlines.Add(new LineBreak());
        }
        doc.Blocks.Add(new Section(key) { BorderBrush = Brushes.Black, BorderThickness = new Thickness(1.5), Padding = new Thickness(14, 12, 14, 4), Margin = new Thickness(0, 0, 0, 6) });
        doc.Blocks.Add(P("Only the characters 0-9 and A-F are used. Dashes and spaces do not matter when typing it in.", 10, false, 18));

        doc.Blocks.Add(P("What this is", 14, true, 4));
        doc.Blocks.Add(P("This key opens the vault without the key drive and without Windows Hello. Anyone who has this sheet and a copy of the vault file can read every password. Keep it where you would keep a passport, not next to the computer, and never photograph it or type it into anything except DPM.", 12, false, 16));

        doc.Blocks.Add(P("Getting back in", 14, true, 4));
        var steps = new List { MarkerStyle = TextMarkerStyle.Decimal, Margin = new Thickness(0, 0, 0, 16), Padding = new Thickness(22, 0, 0, 0) };
        foreach (string s in new[]
        {
            "You need the DPM program folder with its data folder (it contains vault.dpm), or one of the backup files named vault-YYYY-MM-DD.dpm from data\\backups put back as data\\vault.dpm.",
            "Start DPM. On the lock screen press USE RECOVERY KEY and type the key from this sheet.",
            "Once the vault is open, use MENU > Make a new key file to create a fresh key file on a drive of your choice. On a new or reset PC this also sets up Windows Hello for the vault.",
            "If this sheet may have been seen by someone else, treat every password in the vault as known and change the important ones.",
        }) steps.ListItems.Add(new ListItem(P(s, 12, false, 4)));
        doc.Blocks.Add(steps);

        doc.Blocks.Add(P("Where things were when this was printed", 14, true, 4));
        doc.Blocks.Add(new Paragraph(new Run($"Program and vault:  {AppContext.BaseDirectory}\nKey file:           {keyPath}")) { FontFamily = mono, FontSize = 10.5, Margin = new Thickness(0, 0, 0, 16) });
        doc.Blocks.Add(P("Notes (where the backups are, who may use this):", 12, true, 60));
        return doc;
    }

    /// <summary>Shows the Windows print dialog and prints the sheet. Returns false when the user cancelled.</summary>
    public static bool Print(string recoveryKey, Guid vaultId, string keyPath, int accounts)
    {
        var dlg = new PrintDialog();
        if (dlg.ShowDialog() != true) return false;
        FlowDocument doc = Build(recoveryKey, vaultId, keyPath, accounts);
        doc.PageHeight = dlg.PrintableAreaHeight;
        doc.PageWidth = dlg.PrintableAreaWidth;
        dlg.PrintDocument(((IDocumentPaginatorSource)doc).DocumentPaginator, "DPM emergency sheet");
        return true;
    }
}
