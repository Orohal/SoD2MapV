using System;
using System.Windows.Forms;

namespace SoD2MapViewer;

public sealed partial class MainForm
{
    private ToolStripDropDownButton _btnMenuView = null!;
    private ToolStripDropDownButton _btnMenu3D = null!;
    private ToolStripDropDownButton _btnMenuActions = null!;
    private ToolStrip _viewMenusToolStrip = null!;

    private CheckBox _chkShowMaps = null!;
    private CheckBox _chkShowView = null!;
    private CheckBox _chkShowLegend = null!;
    private Button _btnHelp = null!;

    private void InitViewMenus()
    {
        _btnMenuView = new ToolStripDropDownButton(L10n.T("toolbar.menuView", "Ansicht ▾"));
        _btnMenu3D = new ToolStripDropDownButton(L10n.T("toolbar.menu3D", "3D ▾"));
        _btnMenuActions = new ToolStripDropDownButton(L10n.T("toolbar.menuActions", "Aktionen ▾"));

        // Ansicht ▾
        AddCheckMenuItem(_btnMenuView, L10n.T("toolbar.showMaps", "Karten"), _chkShowMaps);
        AddCheckMenuItem(_btnMenuView, L10n.T("toolbar.showMeshCanvas", "Objektliste"), _chkShowView);
        AddCheckMenuItem(_btnMenuView, L10n.T("toolbar.showLegend", "Legende"), _chkShowLegend);
        AddCheckMenuItem(_btnMenuView, L10n.T("toolbar.bg", "Hintergrundkarte (Spiel-Asset)"), _chkBg);
        // Fine-tuning belongs to the 2D background map, not to the 3D menu: keep it reachable
        // (and enabled) regardless of the 3D toggle.
        AddCheckMenuItem(_btnMenuView, L10n.T("toolbar.fineTune", "Feinjustierung (Drag)"), _chkEditBg);
        AddCheckMenuItem(_btnMenuView, L10n.T("toolbar.sites", "Sites (tgc)"), _chkSites);
        AddCheckMenuItem(_btnMenuView, L10n.T("toolbar.view3d", "3D-Ansicht"), _chkView3D);

        // 3D ▾
        AddCheckMenuItem(_btnMenu3D, L10n.T("toolbar.wholeRegion", "Ganze Region"), _chkWholeRegion);
        AddCheckMenuItem(_btnMenu3D, L10n.T("toolbar.wholeMap3D", "Ganze Karte (Mesh)"), _chkWholeMap3D);

        // Aktionen ▾: the source buttons are hidden in the reworked layout, so the menu items
        // invoke the handlers directly. Button.PerformClick() would no-op on an invisible
        // button (Control.CanSelect is false) - that made Auto-Fit/Hilfe silently do nothing.
        AddClickMenuItem(_btnMenuActions, L10n.T("toolbar.autoFitBg", "Auto-Fit Hintergrund"), _btnAutoFitBg,
            () => AutoFitBackgroundClicked(_btnAutoFitBg, EventArgs.Empty));
        AddClickMenuItem(_btnMenuActions, L10n.T("toolbar.help", "? Hilfe"), _btnHelp, ShowShortcutHelp);
        var applyJournalItem = new ToolStripMenuItem(L10n.T("toolbar.applyJournal", "Edit-Journal anwenden"));
        applyJournalItem.Click += (_, _) => ApplyEditJournalToCurrentMap();
        _btnMenuActions.DropDownItems.Add(applyJournalItem);

        _btnMenu3D.Enabled = _chkView3D.Checked;
        _chkView3D.CheckedChanged += (_, _) => _btnMenu3D.Enabled = _chkView3D.Checked;

        _viewMenusToolStrip = new ToolStrip
        {
            GripStyle = ToolStripGripStyle.Hidden,
            Renderer = UiTheme.MenuRenderer,
            BackColor = System.Drawing.Color.Transparent,
            Padding = new Padding(0),
            Margin = new Padding(0),
            AutoSize = true,
        };
        _viewMenusToolStrip.Items.AddRange(new ToolStripItem[] { _btnMenuView, _btnMenu3D, _btnMenuActions });

        // Keep original controls (handlers/tooltips stay) but hide them.
        foreach (var c in new Control[] { _chkShowMaps, _chkShowView, _chkShowLegend, _chkBg, _chkSites, _chkView3D,
                                         _chkWholeRegion, _chkWholeMap3D, _chkEditBg, _btnAutoFitBg, _btnHelp })
            c.Visible = false;
    }

    private static void AddCheckMenuItem(ToolStripDropDownButton menu, string text, CheckBox cb)
    {
        var item = new ToolStripMenuItem(text) { CheckOnClick = true, Checked = cb.Checked };
        cb.CheckedChanged += (_, _) => item.Checked = cb.Checked;
        item.Click += (_, _) =>
        {
            if (cb.Checked != item.Checked)
                cb.Checked = item.Checked;
        };
        menu.DropDownItems.Add(item);
    }

    private static void AddClickMenuItem(ToolStripDropDownButton menu, string text, Button stateSource, Action onClick)
    {
        var item = new ToolStripMenuItem(text) { Enabled = stateSource.Enabled };
        stateSource.EnabledChanged += (_, _) => item.Enabled = stateSource.Enabled;
        item.Click += (_, _) =>
        {
            if (stateSource.Enabled) onClick();
        };
        menu.DropDownItems.Add(item);
    }
}
