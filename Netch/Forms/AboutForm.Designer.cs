namespace Netch.Forms
{
    partial class AboutForm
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
            this.ContentLayout = new System.Windows.Forms.TableLayoutPanel();
            this.BrandLayout = new System.Windows.Forms.TableLayoutPanel();
            this.IdentityLayout = new System.Windows.Forms.TableLayoutPanel();
            this.TitleLabel = new System.Windows.Forms.Label();
            this.VersionLabel = new System.Windows.Forms.Label();
            this.AuthorLabel = new System.Windows.Forms.Label();
            this.NetchPictureBox = new System.Windows.Forms.PictureBox();
            this.Divider = new System.Windows.Forms.Panel();
            this.LinksLayout = new System.Windows.Forms.FlowLayoutPanel();
            this.GitHubLabel = new System.Windows.Forms.LinkLabel();
            this.ChannelLabel = new System.Windows.Forms.LinkLabel();
            this.FooterLayout = new System.Windows.Forms.TableLayoutPanel();
            this.DotNetLabel = new System.Windows.Forms.Label();
            this.CloseButton = new System.Windows.Forms.Button();
            this.ContentLayout.SuspendLayout();
            this.BrandLayout.SuspendLayout();
            this.IdentityLayout.SuspendLayout();
            ((System.ComponentModel.ISupportInitialize)(this.NetchPictureBox)).BeginInit();
            this.LinksLayout.SuspendLayout();
            this.FooterLayout.SuspendLayout();
            this.SuspendLayout();
            //
            // ContentLayout
            //
            this.ContentLayout.AutoSize = true;
            this.ContentLayout.AutoSizeMode = System.Windows.Forms.AutoSizeMode.GrowAndShrink;
            this.ContentLayout.ColumnCount = 1;
            this.ContentLayout.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 100F));
            this.ContentLayout.Controls.Add(this.BrandLayout, 0, 0);
            this.ContentLayout.Controls.Add(this.Divider, 0, 1);
            this.ContentLayout.Controls.Add(this.LinksLayout, 0, 2);
            this.ContentLayout.Controls.Add(this.FooterLayout, 0, 3);
            this.ContentLayout.Dock = System.Windows.Forms.DockStyle.Top;
            this.ContentLayout.Margin = new System.Windows.Forms.Padding(0);
            this.ContentLayout.MinimumSize = new System.Drawing.Size(392, 0);
            this.ContentLayout.Name = "ContentLayout";
            this.ContentLayout.RowCount = 4;
            this.ContentLayout.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.AutoSize));
            this.ContentLayout.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.AutoSize));
            this.ContentLayout.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.AutoSize));
            this.ContentLayout.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.AutoSize));
            this.ContentLayout.TabIndex = 0;
            //
            // BrandLayout
            //
            this.BrandLayout.AutoSize = true;
            this.BrandLayout.AutoSizeMode = System.Windows.Forms.AutoSizeMode.GrowAndShrink;
            this.BrandLayout.ColumnCount = 2;
            this.BrandLayout.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.AutoSize));
            this.BrandLayout.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 100F));
            this.BrandLayout.Controls.Add(this.NetchPictureBox, 0, 0);
            this.BrandLayout.Controls.Add(this.IdentityLayout, 1, 0);
            this.BrandLayout.Dock = System.Windows.Forms.DockStyle.Fill;
            this.BrandLayout.Margin = new System.Windows.Forms.Padding(0, 0, 0, 20);
            this.BrandLayout.Name = "BrandLayout";
            this.BrandLayout.RowCount = 1;
            this.BrandLayout.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.AutoSize));
            this.BrandLayout.TabIndex = 0;
            //
            // IdentityLayout
            //
            this.IdentityLayout.Anchor = System.Windows.Forms.AnchorStyles.Left | System.Windows.Forms.AnchorStyles.Right;
            this.IdentityLayout.AutoSize = true;
            this.IdentityLayout.AutoSizeMode = System.Windows.Forms.AutoSizeMode.GrowAndShrink;
            this.IdentityLayout.ColumnCount = 1;
            this.IdentityLayout.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 100F));
            this.IdentityLayout.Controls.Add(this.TitleLabel, 0, 0);
            this.IdentityLayout.Controls.Add(this.VersionLabel, 0, 1);
            this.IdentityLayout.Controls.Add(this.AuthorLabel, 0, 2);
            this.IdentityLayout.Margin = new System.Windows.Forms.Padding(0);
            this.IdentityLayout.Name = "IdentityLayout";
            this.IdentityLayout.RowCount = 3;
            this.IdentityLayout.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.AutoSize));
            this.IdentityLayout.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.AutoSize));
            this.IdentityLayout.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.AutoSize));
            this.IdentityLayout.TabIndex = 1;
            //
            // TitleLabel
            //
            this.TitleLabel.AutoSize = true;
            this.TitleLabel.Dock = System.Windows.Forms.DockStyle.Fill;
            this.TitleLabel.Font = new System.Drawing.Font("Segoe UI Semibold", 22F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point);
            this.TitleLabel.Margin = new System.Windows.Forms.Padding(0, 0, 0, 4);
            this.TitleLabel.Name = "TitleLabel";
            this.TitleLabel.TabIndex = 0;
            this.TitleLabel.Text = "Netch";
            //
            // VersionLabel
            //
            this.VersionLabel.AutoSize = true;
            this.VersionLabel.Dock = System.Windows.Forms.DockStyle.Fill;
            this.VersionLabel.Margin = new System.Windows.Forms.Padding(0, 0, 0, 8);
            this.VersionLabel.Name = "VersionLabel";
            this.VersionLabel.TabIndex = 1;
            this.VersionLabel.Text = "Version";
            //
            // AuthorLabel
            //
            this.AuthorLabel.AutoSize = true;
            this.AuthorLabel.Dock = System.Windows.Forms.DockStyle.Fill;
            this.AuthorLabel.Margin = new System.Windows.Forms.Padding(0);
            this.AuthorLabel.Name = "AuthorLabel";
            this.AuthorLabel.TabIndex = 2;
            this.AuthorLabel.Text = "Author: Boyce Lig";
            //
            // NetchPictureBox
            //
            this.NetchPictureBox.AccessibleName = "Netch GitHub";
            this.NetchPictureBox.Anchor = System.Windows.Forms.AnchorStyles.Left;
            this.NetchPictureBox.Cursor = System.Windows.Forms.Cursors.Hand;
            this.NetchPictureBox.Image = global::Netch.Properties.Resources.Netch;
            this.NetchPictureBox.Margin = new System.Windows.Forms.Padding(0, 0, 24, 0);
            this.NetchPictureBox.Name = "NetchPictureBox";
            this.NetchPictureBox.Size = new System.Drawing.Size(96, 96);
            this.NetchPictureBox.SizeMode = System.Windows.Forms.PictureBoxSizeMode.Zoom;
            this.NetchPictureBox.TabIndex = 0;
            this.NetchPictureBox.TabStop = false;
            this.NetchPictureBox.Click += new System.EventHandler(this.NetchPictureBox_Click);
            //
            // Divider
            //
            this.Divider.Dock = System.Windows.Forms.DockStyle.Top;
            this.Divider.Margin = new System.Windows.Forms.Padding(0, 0, 0, 8);
            this.Divider.Name = "Divider";
            this.Divider.Size = new System.Drawing.Size(392, 1);
            this.Divider.TabIndex = 1;
            //
            // LinksLayout
            //
            this.LinksLayout.AutoSize = true;
            this.LinksLayout.AutoSizeMode = System.Windows.Forms.AutoSizeMode.GrowAndShrink;
            this.LinksLayout.Controls.Add(this.GitHubLabel);
            this.LinksLayout.Controls.Add(this.ChannelLabel);
            this.LinksLayout.Dock = System.Windows.Forms.DockStyle.Fill;
            this.LinksLayout.Margin = new System.Windows.Forms.Padding(0, 0, 0, 16);
            this.LinksLayout.Name = "LinksLayout";
            this.LinksLayout.TabIndex = 2;
            //
            // GitHubLabel
            //
            this.GitHubLabel.AutoSize = true;
            this.GitHubLabel.Margin = new System.Windows.Forms.Padding(0, 8, 24, 8);
            this.GitHubLabel.Name = "GitHubLabel";
            this.GitHubLabel.TabIndex = 0;
            this.GitHubLabel.TabStop = true;
            this.GitHubLabel.Text = "GitHub";
            this.GitHubLabel.LinkClicked += new System.Windows.Forms.LinkLabelLinkClickedEventHandler(this.GitHubLabel_LinkClicked);
            //
            // ChannelLabel
            //
            this.ChannelLabel.AutoSize = true;
            this.ChannelLabel.Margin = new System.Windows.Forms.Padding(0, 8, 0, 8);
            this.ChannelLabel.Name = "ChannelLabel";
            this.ChannelLabel.TabIndex = 1;
            this.ChannelLabel.TabStop = true;
            this.ChannelLabel.Text = "Telegram Channel";
            this.ChannelLabel.LinkClicked += new System.Windows.Forms.LinkLabelLinkClickedEventHandler(this.ChannelLabel_LinkClicked);
            //
            // FooterLayout
            //
            this.FooterLayout.AutoSize = true;
            this.FooterLayout.AutoSizeMode = System.Windows.Forms.AutoSizeMode.GrowAndShrink;
            this.FooterLayout.ColumnCount = 2;
            this.FooterLayout.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 100F));
            this.FooterLayout.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.AutoSize));
            this.FooterLayout.Controls.Add(this.DotNetLabel, 0, 0);
            this.FooterLayout.Controls.Add(this.CloseButton, 1, 0);
            this.FooterLayout.Dock = System.Windows.Forms.DockStyle.Fill;
            this.FooterLayout.Margin = new System.Windows.Forms.Padding(0);
            this.FooterLayout.Name = "FooterLayout";
            this.FooterLayout.RowCount = 1;
            this.FooterLayout.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.AutoSize));
            this.FooterLayout.TabIndex = 3;
            //
            // DotNetLabel
            //
            this.DotNetLabel.Anchor = System.Windows.Forms.AnchorStyles.Left;
            this.DotNetLabel.AutoSize = true;
            this.DotNetLabel.Margin = new System.Windows.Forms.Padding(0, 0, 16, 0);
            this.DotNetLabel.Name = "DotNetLabel";
            this.DotNetLabel.TabIndex = 0;
            this.DotNetLabel.Text = ".NET";
            //
            // CloseButton
            //
            this.CloseButton.AutoSize = true;
            this.CloseButton.AutoSizeMode = System.Windows.Forms.AutoSizeMode.GrowAndShrink;
            this.CloseButton.DialogResult = System.Windows.Forms.DialogResult.Cancel;
            this.CloseButton.Margin = new System.Windows.Forms.Padding(0);
            this.CloseButton.MinimumSize = new System.Drawing.Size(80, 32);
            this.CloseButton.Name = "CloseButton";
            this.CloseButton.TabIndex = 1;
            this.CloseButton.Text = "Close";
            this.CloseButton.UseVisualStyleBackColor = true;
            //
            // AboutForm
            //
            this.AcceptButton = this.CloseButton;
            this.AutoScaleDimensions = new System.Drawing.SizeF(96F, 96F);
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Dpi;
            this.AutoSize = true;
            this.AutoSizeMode = System.Windows.Forms.AutoSizeMode.GrowOnly;
            this.CancelButton = this.CloseButton;
            this.ClientSize = new System.Drawing.Size(440, 252);
            this.Controls.Add(this.ContentLayout);
            this.Font = new System.Drawing.Font("Segoe UI", 9.25F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point);
            this.FormBorderStyle = System.Windows.Forms.FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.Name = "AboutForm";
            this.Padding = new System.Windows.Forms.Padding(24);
            this.ShowInTaskbar = false;
            this.StartPosition = System.Windows.Forms.FormStartPosition.CenterParent;
            this.Text = "About";
            this.Load += new System.EventHandler(this.AboutForm_Load);
            this.ContentLayout.ResumeLayout(false);
            this.ContentLayout.PerformLayout();
            this.BrandLayout.ResumeLayout(false);
            this.BrandLayout.PerformLayout();
            this.IdentityLayout.ResumeLayout(false);
            this.IdentityLayout.PerformLayout();
            ((System.ComponentModel.ISupportInitialize)(this.NetchPictureBox)).EndInit();
            this.LinksLayout.ResumeLayout(false);
            this.LinksLayout.PerformLayout();
            this.FooterLayout.ResumeLayout(false);
            this.FooterLayout.PerformLayout();
            this.ResumeLayout(false);
            this.PerformLayout();
        }

        #endregion

        private System.Windows.Forms.TableLayoutPanel ContentLayout;
        private System.Windows.Forms.TableLayoutPanel BrandLayout;
        private System.Windows.Forms.TableLayoutPanel IdentityLayout;
        private System.Windows.Forms.Label TitleLabel;
        private System.Windows.Forms.Label VersionLabel;
        private System.Windows.Forms.Label AuthorLabel;
        private System.Windows.Forms.PictureBox NetchPictureBox;
        private System.Windows.Forms.Panel Divider;
        private System.Windows.Forms.FlowLayoutPanel LinksLayout;
        private System.Windows.Forms.LinkLabel GitHubLabel;
        private System.Windows.Forms.LinkLabel ChannelLabel;
        private System.Windows.Forms.TableLayoutPanel FooterLayout;
        private System.Windows.Forms.Label DotNetLabel;
        private System.Windows.Forms.Button CloseButton;
    }
}
