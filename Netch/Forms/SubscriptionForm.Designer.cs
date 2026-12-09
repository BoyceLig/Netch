namespace Netch.Forms
{
    partial class SubscriptionForm
    {
        /// <summary>
        /// Required designer variable.
        /// </summary>
        private System.ComponentModel.IContainer components = null;

        /// <summary>
        /// Clean up any resources being used.
        /// </summary>
        /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null))
            {
                components.Dispose();
            }
            base.Dispose(disposing);
        }

        #region Windows Form Designer generated code

        /// <summary>
        /// Required method for Designer support - do not modify
        /// the contents of this method with the code editor.
        /// </summary>
        private void InitializeComponent()
        {
            this.components = new System.ComponentModel.Container();
            this.AddSubscriptionBox = new System.Windows.Forms.GroupBox();
            this.RemarkLabel = new System.Windows.Forms.Label();
            this.RemarkTextBox = new System.Windows.Forms.TextBox();
            this.LinkLabel = new System.Windows.Forms.Label();
            this.LinkTextBox = new System.Windows.Forms.TextBox();
            this.UserAgentLabel = new System.Windows.Forms.Label();
            this.UserAgentComboBox = new UserAgentComboBox();
            this.EditorTableLayoutPanel = new System.Windows.Forms.TableLayoutPanel();
            this.UserAgentTableLayoutPanel = new System.Windows.Forms.TableLayoutPanel();
            this.EditButtonsPanel = new System.Windows.Forms.FlowLayoutPanel();
            this.UnselectButton = new System.Windows.Forms.Button();
            this.AddButton = new System.Windows.Forms.Button();
            this.SubscriptionLinkListView = new SubscriptionOrderListView();
            this.EnableColumnHeader = new System.Windows.Forms.ColumnHeader();
            this.RemarkColumnHeader = new System.Windows.Forms.ColumnHeader();
            this.LinkColumnHeader = new System.Windows.Forms.ColumnHeader();
            this.UserAgentHeader = new System.Windows.Forms.ColumnHeader();
            this.pContextMenuStrip = new System.Windows.Forms.ContextMenuStrip(this.components);
            this.DeleteToolStripMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.DeleteServersToolStripMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.CopyLinkToolStripMenuItem = new System.Windows.Forms.ToolStripMenuItem();
            this.MainTableLayoutPanel = new System.Windows.Forms.TableLayoutPanel();
            this.AddSubscriptionBox.SuspendLayout();
            this.EditorTableLayoutPanel.SuspendLayout();
            this.UserAgentTableLayoutPanel.SuspendLayout();
            this.EditButtonsPanel.SuspendLayout();
            this.pContextMenuStrip.SuspendLayout();
            this.MainTableLayoutPanel.SuspendLayout();
            this.SuspendLayout();
            //
            // AddSubscriptionBox
            //
            this.AddSubscriptionBox.AutoSize = true;
            this.AddSubscriptionBox.AutoSizeMode = System.Windows.Forms.AutoSizeMode.GrowAndShrink;
            this.AddSubscriptionBox.Controls.Add(this.EditorTableLayoutPanel);
            this.AddSubscriptionBox.Dock = System.Windows.Forms.DockStyle.Fill;
            this.AddSubscriptionBox.Location = new System.Drawing.Point(15, 255);
            this.AddSubscriptionBox.Name = "AddSubscriptionBox";
            this.AddSubscriptionBox.Padding = new System.Windows.Forms.Padding(12, 8, 12, 10);
            this.AddSubscriptionBox.Size = new System.Drawing.Size(670, 162);
            this.AddSubscriptionBox.TabIndex = 1;
            this.AddSubscriptionBox.TabStop = false;
            //
            // EditorTableLayoutPanel
            //
            this.EditorTableLayoutPanel.AutoSize = true;
            this.EditorTableLayoutPanel.AutoSizeMode = System.Windows.Forms.AutoSizeMode.GrowAndShrink;
            this.EditorTableLayoutPanel.ColumnCount = 2;
            this.EditorTableLayoutPanel.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.AutoSize));
            this.EditorTableLayoutPanel.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 100F));
            this.EditorTableLayoutPanel.Controls.Add(this.RemarkLabel, 0, 0);
            this.EditorTableLayoutPanel.Controls.Add(this.RemarkTextBox, 1, 0);
            this.EditorTableLayoutPanel.Controls.Add(this.LinkLabel, 0, 1);
            this.EditorTableLayoutPanel.Controls.Add(this.LinkTextBox, 1, 1);
            this.EditorTableLayoutPanel.Controls.Add(this.UserAgentLabel, 0, 2);
            this.EditorTableLayoutPanel.Controls.Add(this.UserAgentTableLayoutPanel, 1, 2);
            this.EditorTableLayoutPanel.Controls.Add(this.EditButtonsPanel, 1, 3);
            this.EditorTableLayoutPanel.Dock = System.Windows.Forms.DockStyle.Top;
            this.EditorTableLayoutPanel.Location = new System.Drawing.Point(12, 25);
            this.EditorTableLayoutPanel.Margin = new System.Windows.Forms.Padding(0);
            this.EditorTableLayoutPanel.Name = "EditorTableLayoutPanel";
            this.EditorTableLayoutPanel.RowCount = 4;
            this.EditorTableLayoutPanel.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.AutoSize));
            this.EditorTableLayoutPanel.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.AutoSize));
            this.EditorTableLayoutPanel.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.AutoSize));
            this.EditorTableLayoutPanel.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.AutoSize));
            this.EditorTableLayoutPanel.Size = new System.Drawing.Size(646, 127);
            this.EditorTableLayoutPanel.TabIndex = 0;
            //
            // RemarkLabel
            //
            this.RemarkLabel.Anchor = System.Windows.Forms.AnchorStyles.Left;
            this.RemarkLabel.AutoSize = true;
            this.RemarkLabel.Margin = new System.Windows.Forms.Padding(0, 5, 16, 5);
            this.RemarkLabel.Name = "RemarkLabel";
            this.RemarkLabel.TabIndex = 0;
            this.RemarkLabel.Text = "Remark";
            //
            // RemarkTextBox
            //
            this.RemarkTextBox.Anchor = System.Windows.Forms.AnchorStyles.Left | System.Windows.Forms.AnchorStyles.Right;
            this.RemarkTextBox.Margin = new System.Windows.Forms.Padding(0, 4, 0, 4);
            this.RemarkTextBox.Name = "RemarkTextBox";
            this.RemarkTextBox.Size = new System.Drawing.Size(545, 23);
            this.RemarkTextBox.TabIndex = 1;
            //
            // LinkLabel
            //
            this.LinkLabel.Anchor = System.Windows.Forms.AnchorStyles.Left;
            this.LinkLabel.AutoSize = true;
            this.LinkLabel.Margin = new System.Windows.Forms.Padding(0, 5, 16, 5);
            this.LinkLabel.Name = "LinkLabel";
            this.LinkLabel.TabIndex = 2;
            this.LinkLabel.Text = "Link";
            //
            // LinkTextBox
            //
            this.LinkTextBox.Anchor = System.Windows.Forms.AnchorStyles.Left | System.Windows.Forms.AnchorStyles.Right;
            this.LinkTextBox.Margin = new System.Windows.Forms.Padding(0, 4, 0, 4);
            this.LinkTextBox.Name = "LinkTextBox";
            this.LinkTextBox.Size = new System.Drawing.Size(545, 23);
            this.LinkTextBox.TabIndex = 3;
            //
            // UserAgentLabel
            //
            this.UserAgentLabel.Anchor = System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Left;
            this.UserAgentLabel.AutoSize = true;
            this.UserAgentLabel.Margin = new System.Windows.Forms.Padding(0, 7, 16, 5);
            this.UserAgentLabel.Name = "UserAgentLabel";
            this.UserAgentLabel.TabIndex = 4;
            this.UserAgentLabel.Text = "User-Agent";
            //
            // UserAgentTableLayoutPanel
            //
            this.UserAgentTableLayoutPanel.AutoSize = true;
            this.UserAgentTableLayoutPanel.AutoSizeMode = System.Windows.Forms.AutoSizeMode.GrowAndShrink;
            this.UserAgentTableLayoutPanel.ColumnCount = 1;
            this.UserAgentTableLayoutPanel.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 100F));
            this.UserAgentTableLayoutPanel.Controls.Add(this.UserAgentComboBox, 0, 0);
            this.UserAgentTableLayoutPanel.Dock = System.Windows.Forms.DockStyle.Fill;
            this.UserAgentTableLayoutPanel.Margin = System.Windows.Forms.Padding.Empty;
            this.UserAgentTableLayoutPanel.Name = "UserAgentTableLayoutPanel";
            this.UserAgentTableLayoutPanel.RowCount = 1;
            this.UserAgentTableLayoutPanel.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.AutoSize));
            this.UserAgentTableLayoutPanel.TabIndex = 5;

            this.UserAgentComboBox.Anchor = System.Windows.Forms.AnchorStyles.Left | System.Windows.Forms.AnchorStyles.Right;
            this.UserAgentComboBox.Margin = new System.Windows.Forms.Padding(0, 4, 0, 4);
            this.UserAgentComboBox.Name = "UserAgentComboBox";
            this.UserAgentComboBox.AccessibleName = "User-Agent";
            this.UserAgentComboBox.TabIndex = 0;

            //
            // EditButtonsPanel
            //
            this.EditButtonsPanel.Anchor = System.Windows.Forms.AnchorStyles.Right;
            this.EditButtonsPanel.AutoSize = true;
            this.EditButtonsPanel.AutoSizeMode = System.Windows.Forms.AutoSizeMode.GrowAndShrink;
            this.EditButtonsPanel.Controls.Add(this.AddButton);
            this.EditButtonsPanel.Controls.Add(this.UnselectButton);
            this.EditButtonsPanel.FlowDirection = System.Windows.Forms.FlowDirection.RightToLeft;
            this.EditButtonsPanel.Margin = new System.Windows.Forms.Padding(0, 8, 0, 0);
            this.EditButtonsPanel.Name = "EditButtonsPanel";
            this.EditButtonsPanel.TabIndex = 6;
            this.EditButtonsPanel.WrapContents = false;
            //
            // UnselectButton
            //
            this.UnselectButton.AutoSize = true;
            this.UnselectButton.AutoSizeMode = System.Windows.Forms.AutoSizeMode.GrowAndShrink;
            this.UnselectButton.Margin = new System.Windows.Forms.Padding(0);
            this.UnselectButton.MinimumSize = new System.Drawing.Size(96, 28);
            this.UnselectButton.Name = "UnselectButton";
            this.UnselectButton.TabIndex = 0;
            this.UnselectButton.Text = "Unselect";
            this.UnselectButton.UseVisualStyleBackColor = true;
            this.UnselectButton.Click += new System.EventHandler(this.UnselectButton_Click);
            //
            // AddButton
            //
            this.AddButton.AutoSize = true;
            this.AddButton.AutoSizeMode = System.Windows.Forms.AutoSizeMode.GrowAndShrink;
            this.AddButton.Margin = new System.Windows.Forms.Padding(8, 0, 0, 0);
            this.AddButton.MinimumSize = new System.Drawing.Size(110, 28);
            this.AddButton.Name = "AddButton";
            this.AddButton.TabIndex = 1;
            this.AddButton.Text = "Add";
            this.AddButton.UseVisualStyleBackColor = true;
            this.AddButton.Click += new System.EventHandler(this.AddButton_Click);
            //
            // SubscriptionLinkListView
            //
            this.SubscriptionLinkListView.AllowColumnReorder = true;
            this.SubscriptionLinkListView.CheckBoxes = true;
            this.SubscriptionLinkListView.Columns.AddRange(new System.Windows.Forms.ColumnHeader[] {
            this.EnableColumnHeader,
            this.RemarkColumnHeader,
            this.LinkColumnHeader,
            this.UserAgentHeader});
            this.SubscriptionLinkListView.Dock = System.Windows.Forms.DockStyle.Fill;
            this.SubscriptionLinkListView.FullRowSelect = true;
            this.SubscriptionLinkListView.HideSelection = false;
            this.SubscriptionLinkListView.Location = new System.Drawing.Point(15, 15);
            this.SubscriptionLinkListView.MultiSelect = false;
            this.SubscriptionLinkListView.Name = "SubscriptionLinkListView";
            this.SubscriptionLinkListView.Size = new System.Drawing.Size(670, 234);
            this.SubscriptionLinkListView.TabIndex = 0;
            this.SubscriptionLinkListView.UseCompatibleStateImageBehavior = false;
            this.SubscriptionLinkListView.View = System.Windows.Forms.View.Details;
            this.SubscriptionLinkListView.ItemChecked += new System.Windows.Forms.ItemCheckedEventHandler(this.SubscriptionLinkListView_ItemChecked);
            this.SubscriptionLinkListView.SelectedIndexChanged += new System.EventHandler(this.SubscriptionLinkListView_SelectedIndexChanged);
            this.SubscriptionLinkListView.MouseUp += new System.Windows.Forms.MouseEventHandler(this.SubscriptionLinkListView_MouseUp);
            //
            // EnableColumnHeader
            //
            this.EnableColumnHeader.Text = "Status";
            //
            // RemarkColumnHeader
            //
            this.RemarkColumnHeader.Text = "Remark";
            this.RemarkColumnHeader.Width = 120;
            //
            // LinkColumnHeader
            //
            this.LinkColumnHeader.Text = "Link";
            this.LinkColumnHeader.Width = 364;
            //
            // UserAgentHeader
            //
            this.UserAgentHeader.Text = "User-Agent";
            this.UserAgentHeader.Width = 120;
            //
            // pContextMenuStrip
            //
            this.pContextMenuStrip.Items.AddRange(new System.Windows.Forms.ToolStripItem[] {
            this.DeleteToolStripMenuItem,
            this.DeleteServersToolStripMenuItem,
            this.CopyLinkToolStripMenuItem});
            this.pContextMenuStrip.Name = "pContextMenuStrip";
            this.pContextMenuStrip.Size = new System.Drawing.Size(161, 70);
            //
            // DeleteToolStripMenuItem
            //
            this.DeleteToolStripMenuItem.Name = "DeleteToolStripMenuItem";
            this.DeleteToolStripMenuItem.Size = new System.Drawing.Size(160, 22);
            this.DeleteToolStripMenuItem.Text = "Delete";
            this.DeleteToolStripMenuItem.Click += new System.EventHandler(this.DeleteToolStripMenuItem_Click);
            //
            // DeleteServersToolStripMenuItem
            //
            this.DeleteServersToolStripMenuItem.Name = "DeleteServersToolStripMenuItem";
            this.DeleteServersToolStripMenuItem.Size = new System.Drawing.Size(160, 22);
            this.DeleteServersToolStripMenuItem.Text = "Delete Servers";
            this.DeleteServersToolStripMenuItem.Click += new System.EventHandler(this.DeleteServersToolStripMenuItem_Click);
            //
            // CopyLinkToolStripMenuItem
            //
            this.CopyLinkToolStripMenuItem.Name = "CopyLinkToolStripMenuItem";
            this.CopyLinkToolStripMenuItem.Size = new System.Drawing.Size(160, 22);
            this.CopyLinkToolStripMenuItem.Text = "Copy link";
            this.CopyLinkToolStripMenuItem.Click += new System.EventHandler(this.CopyLinkToolStripMenuItem_Click);
            //
            // MainTableLayoutPanel
            //
            this.MainTableLayoutPanel.ColumnCount = 1;
            this.MainTableLayoutPanel.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 50F));
            this.MainTableLayoutPanel.Controls.Add(this.SubscriptionLinkListView, 0, 0);
            this.MainTableLayoutPanel.Controls.Add(this.AddSubscriptionBox, 0, 1);
            this.MainTableLayoutPanel.Dock = System.Windows.Forms.DockStyle.Fill;
            this.MainTableLayoutPanel.Location = new System.Drawing.Point(0, 0);
            this.MainTableLayoutPanel.Name = "MainTableLayoutPanel";
            this.MainTableLayoutPanel.Padding = new System.Windows.Forms.Padding(12);
            this.MainTableLayoutPanel.RowCount = 2;
            this.MainTableLayoutPanel.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Percent, 100F));
            this.MainTableLayoutPanel.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.AutoSize));
            this.MainTableLayoutPanel.Size = new System.Drawing.Size(700, 462);
            this.MainTableLayoutPanel.TabIndex = 11;
            //
            // SubscriptionForm
            //
            this.AutoScaleDimensions = new System.Drawing.SizeF(96F, 96F);
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Dpi;
            this.ClientSize = new System.Drawing.Size(700, 462);
            this.Controls.Add(this.MainTableLayoutPanel);
            this.Font = new System.Drawing.Font("微软雅黑", 9F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point);
            this.FormBorderStyle = System.Windows.Forms.FormBorderStyle.FixedSingle;
            this.Margin = new System.Windows.Forms.Padding(3, 4, 3, 4);
            this.MaximizeBox = false;
            this.Name = "SubscriptionForm";
            this.StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen;
            this.Text = "Subscription";
            this.FormClosing += new System.Windows.Forms.FormClosingEventHandler(this.SubscriptionForm_FormClosing);
            this.AddSubscriptionBox.ResumeLayout(false);
            this.AddSubscriptionBox.PerformLayout();
            this.EditorTableLayoutPanel.ResumeLayout(false);
            this.EditorTableLayoutPanel.PerformLayout();
            this.UserAgentTableLayoutPanel.ResumeLayout(false);
            this.UserAgentTableLayoutPanel.PerformLayout();
            this.EditButtonsPanel.ResumeLayout(false);
            this.EditButtonsPanel.PerformLayout();
            this.pContextMenuStrip.ResumeLayout(false);
            this.MainTableLayoutPanel.ResumeLayout(false);
            this.MainTableLayoutPanel.PerformLayout();
            this.ResumeLayout(false);

        }
        private System.Windows.Forms.ColumnHeader EnableColumnHeader;

        private System.Windows.Forms.TableLayoutPanel MainTableLayoutPanel;
        private System.Windows.Forms.Button UnselectButton;
        private System.Windows.Forms.GroupBox AddSubscriptionBox;
        private System.Windows.Forms.Label RemarkLabel;
        private System.Windows.Forms.TextBox LinkTextBox;
        private System.Windows.Forms.Label LinkLabel;
        private System.Windows.Forms.TextBox RemarkTextBox;
        private System.Windows.Forms.Button AddButton;
        private SubscriptionOrderListView SubscriptionLinkListView;
        private System.Windows.Forms.ColumnHeader RemarkColumnHeader;
        private System.Windows.Forms.ColumnHeader LinkColumnHeader;
        private System.Windows.Forms.ContextMenuStrip pContextMenuStrip;
        private System.Windows.Forms.ToolStripMenuItem DeleteToolStripMenuItem;
        private System.Windows.Forms.ToolStripMenuItem CopyLinkToolStripMenuItem;
        private System.Windows.Forms.Label UserAgentLabel;
        private UserAgentComboBox UserAgentComboBox;
        private System.Windows.Forms.TableLayoutPanel EditorTableLayoutPanel;
        private System.Windows.Forms.TableLayoutPanel UserAgentTableLayoutPanel;
        private System.Windows.Forms.FlowLayoutPanel EditButtonsPanel;
        private System.Windows.Forms.ColumnHeader UserAgentHeader;

        #endregion

        private System.Windows.Forms.ToolStripMenuItem DeleteServersToolStripMenuItem;
    }
}
