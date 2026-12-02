using System.Drawing;
using System.Windows.Forms;

namespace TrafficLab;

internal static class CaptureDialogStyle
{
    internal static void Initialize(Form dialog, string title, Size client, Size minimum)
    {
        dialog.Text = title;
        dialog.StartPosition = FormStartPosition.CenterParent;
        dialog.Font = new Font("Yu Gothic UI", 10);
        dialog.ClientSize = client;
        dialog.MinimumSize = minimum;
        dialog.BackColor = Color.FromArgb(20, 27, 40);
        dialog.ForeColor = Graph.Ink;
        dialog.Padding = new Padding(12);
    }

    internal static DataGridView Grid()
    {
        var grid = ScenarioEditor.Grid();
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.AllowUserToAddRows = grid.AllowUserToDeleteRows = false;
        grid.RowHeadersVisible = false;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        return grid;
    }

    internal static FlowLayoutPanel Actions(params Control[] controls)
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft };
        foreach (Control control in controls)
        {
            if (control is not Button button) continue;
            button.FlatStyle = FlatStyle.Flat;
            button.BackColor = Color.FromArgb(37, 49, 67);
            button.ForeColor = Graph.Ink;
            button.FlatAppearance.BorderColor = Color.FromArgb(90, 107, 129);
        }
        panel.Controls.AddRange(controls);
        return panel;
    }
}
