using System;
using System.Drawing;
using System.Windows.Forms;

namespace PaveMetric
{
    public partial class ErrorLayerControl : UserControl
    {
        bool isActive = false;
        ErrorLayerGroup parentGroup = null;
        string layerName = "Anonymous";
        Color layerColor = Color.Gray;
        int errorCode;

        public string LayerName
        {
            get => layerName;
            set
            {
                layerName = value;
                if (label_LayerName != null)
                    label_LayerName.Text = value;
                button_Select.AccessibleName = value + " – rajzolás";
                button_Delete.AccessibleName = value + " – törlési mód";
                checkBox_Visible.AccessibleName = value + " – látható";
            }
        }

        public bool IsVisible
        {
            get => checkBox_Visible.Checked;
            set => checkBox_Visible.Checked = value;
        }

        public Color LayerColor
        {
            get => layerColor;
            set
            {
                if (layerColor == value && button_Color?.BackColor == value) return;
                layerColor = value;
                if (button_Color != null)
                    button_Color.BackColor = value;
                LayerColorChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public int ErrorCode
        {
            get => errorCode;
            set { errorCode = value; button_Color?.Invalidate(); }
        }

        public bool IsActive
        {
            get => isActive;
            set
            {
                isActive = value;
                Color bg = isActive ? Theme.AccentSoft : Theme.Surface;
                BackColor = bg;
                if (label_LayerName != null)
                {
                    label_LayerName.BackColor = bg;
                    label_LayerName.ForeColor = isActive ? Theme.Accent : Theme.Text;
                }
                if (button_Select != null)
                    button_Select.FlatAppearance.BorderColor = isActive ? Theme.Accent : Theme.Border;
            }
        }

        public event EventHandler LayerColorChanged;
        public event EventHandler OnActionButtonClick;
        public event EventHandler OnDeleteButtonClick;
        public event EventHandler OnVisibleStateChanged;

        public ErrorType ToErrorType() => new ErrorType(errorCode, layerName, layerColor);

        public ErrorLayerControl(ErrorLayerGroup ParentGroup)
        {
            parentGroup = ParentGroup;
            InitializeComponent();
            Theme.Apply(this);
            AppIcons.Set(button_Select, "Mark"); AppIcons.Set(button_Delete, "Remove");
            button_Color.AccessibleName = "Hibajelölés színe és vonalmintája";
            button_Color.FlatAppearance.BorderColor = Theme.Border;
            button_Color.Paint += (s, e) => ErrorOverlay.DrawSwatch(e.Graphics, button_Color.ClientRectangle,
                errorCode, layerColor, DeviceDpi / 96f);
        }

        private void button_Color_Click(object sender, EventArgs e)
        {
            using var dlg = new ColorDialog { Color = layerColor, FullOpen = true };
            if (dlg.ShowDialog() == DialogResult.OK)
                LayerColor = dlg.Color;
        }

        private void button_Select_Click(object sender, EventArgs e)
        {
            OnActionButtonClick?.Invoke(this, EventArgs.Empty);
        }

        private void button_Delete_Click(object sender, EventArgs e)
        {
            OnDeleteButtonClick?.Invoke(this, EventArgs.Empty);
        }

        private void checkBox_Visible_CheckedChanged(object sender, EventArgs e)
        {
            OnVisibleStateChanged?.Invoke(this, e);
        }
    }
}
