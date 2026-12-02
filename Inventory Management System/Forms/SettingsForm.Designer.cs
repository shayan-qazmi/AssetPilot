// Forms/SettingsForm.Designer.cs
namespace Inventory_Management_System.Forms
{
    partial class SettingsForm
    {
        private System.ComponentModel.IContainer components = null!;

        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null))
                components.Dispose();
            base.Dispose(disposing);
        }

        #region Windows Form Designer generated code
        private void InitializeComponent()
        {
            SuspendLayout();
            AutoScaleDimensions = new System.Drawing.SizeF(7F, 15F);
            AutoScaleMode       = System.Windows.Forms.AutoScaleMode.Font;
            ClientSize          = new System.Drawing.Size(1200, 750);
            Name                = "SettingsForm";
            Text                = "Settings";
            ResumeLayout(false);
        }
        #endregion

        // All controls are created in code via BuildUI() in SettingsForm.cs
        // No controls declared here to avoid double-instantiation and overlap
        private System.Windows.Forms.TextBox  txtCompany     = null!;
        private System.Windows.Forms.TextBox  txtPrinterName = null!;
        private System.Windows.Forms.TextBox  txtLabelWidth  = null!;
        private System.Windows.Forms.TextBox  txtLabelHeight = null!;
        private System.Windows.Forms.Button   btnSave        = null!;
        private System.Windows.Forms.Button   btnTestPrint   = null!;

        // ── General panel v2 fields ──────────────────────────────────────
        private System.Windows.Forms.PictureBox _logoPictureBox  = null!;
        private System.Windows.Forms.Label      _lblLogoInitial  = null!;
        private System.Windows.Forms.Label      _lblConnStatusDot = null!;
        private System.Windows.Forms.Label      _lblRecordCounts  = null!;
        // Danger-zone checkbox fields
        private System.Windows.Forms.CheckBox _chkDelEquipment    = null!;
        private System.Windows.Forms.CheckBox _chkDelEmployees    = null!;
        private System.Windows.Forms.CheckBox _chkDelLocations    = null!;
        private System.Windows.Forms.CheckBox _chkDelAllocations  = null!;
        private System.Windows.Forms.CheckBox _chkDelTransfers    = null!;
        private System.Windows.Forms.CheckBox _chkDelCheckInOut   = null!;
        private System.Windows.Forms.CheckBox _chkDelMaintenance  = null!;
        private System.Windows.Forms.CheckBox _chkDelLogs         = null!;
        private System.Windows.Forms.CheckBox _chkDelCategories   = null!;
        private System.Windows.Forms.CheckBox _chkDelDeletedItems = null!;
        private System.Windows.Forms.Label    _lblDangerPreview   = null!;
        private System.Windows.Forms.TextBox  _txtDangerConfirm   = null!;
        private System.Windows.Forms.TextBox  _txtDangerPassword  = null!;
        private System.Windows.Forms.Button   _btnDeleteSelected  = null!;
    }
}