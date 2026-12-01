using System;
using System.Drawing;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.IO;
using System.Collections.Generic;
using System.Linq;

namespace PaveMetric
{
    public partial class MainForm : Form
    {
        Project _project = new Project();
        byte[] savedProjectStamp;
        readonly Stack<EditOperation> _undoStack = new Stack<EditOperation>();
        readonly Stack<EditOperation> _redoStack = new Stack<EditOperation>();
        bool _loadingCalibration;
        Action _beforeBoundaryEdit;
        Bitmap _perspectiveBitmap;
        Bitmap _topViewBitmap;
        readonly object _prefetchSync = new object();
        string _prefetchFileName;
        string _requestedPrefetch;
        bool _prefetchRunning;
        Bitmap _prefetchBitmap;
        ErrorTypeToolbox _errorTypeToolbox;
        ToolStripButton _button_ErrorTypes;
        readonly ToolStripDropDownButton _fitCheck = new ToolStripDropDownButton("Illesztéspróba")
        {
            Enabled = false,
            ToolTipText = "A háló eltérése a fotón megjelölt festéstől vagy burkolatszéltől"
        };
        readonly ToolTip toolTip_Dimensions = new ToolTip();

        readonly Label anchorCaption = new Label { Text = "Új jelölés rögzítése" };
        readonly ComboBox anchorPicker = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        readonly Label photoNotice = new Label { Dock = DockStyle.Top, AutoSize = true, Visible = false,
            Padding = new Padding(7, 4, 7, 4), BackColor = Color.LemonChiffon, ForeColor = Color.FromArgb(72, 43, 0),
            AccessibleRole = AccessibleRole.StaticText };
        private sealed record CalibrationIssue(string Message, params RoadBoundary[] Sides);
        readonly Dictionary<PavementPhoto, CalibrationIssue> calibrationIssues = new();
        string deletionResult;
        bool pendingEdgeWarning;
        DefectAnchor newErrorAnchor = DefectAnchor.Photo;

        void RefreshAnchorPicker()
        {
            var selected = drawingArea.SelectedError;
            anchorCaption.Text = selected == null ? "Új jelölés rögzítése" : "Kijelölt hiba rögzítése";
            anchorPicker.AccessibleName = anchorCaption.Text;
            anchorPicker.Enabled = drawingArea.Photo != null && _project.ActualPhoto?.PerspectiveCorrection.Normalized == true;
            anchorPicker.SelectedIndex = (int)(selected?.Anchor ?? newErrorAnchor);
        }

        void CommitAnchorChoice()
        {
            var next = (DefectAnchor)anchorPicker.SelectedIndex;
            var selected = drawingArea.SelectedError;
            if (selected == null)
            {
                newErrorAnchor = next;
                if (drawingArea.OutlineVertexCount > 0 && next != DefectAnchor.Photo)
                    drawingArea.Command = 10;
                if (drawingArea.Command == 10 && drawingArea.ActualError != null)
                    drawingArea.ActualError.Anchor = next;
            }
            else if (selected.Anchor != next)
            {
                var before = selected.Clone();
                var photo = _project.ActualPhoto;
                selected.ChangeAnchor(next, photo.PerspectiveCorrection, photo.Section);
                var after = selected.Clone();
                RecordDefectOperation(() => selected.CopyBoundsFrom(before), () => selected.CopyBoundsFrom(after));
            }
            UpdateCoordinateStatus();
            drawingArea.Focus();
        }

        public MainForm()
        {
            InitializeComponent();
            var pane = splitContainer1.Panel2;
            pane.Controls.Add(photoNotice);
            photoNotice.SendToBack();
            pane.Resize += (_, _) => photoNotice.MaximumSize = new Size(Math.Max(1, pane.ClientSize.Width), 0);
            photoNotice.MaximumSize = new Size(Math.Max(1, pane.ClientSize.Width), 0);
            anchorPicker.Items.AddRange(new[] { "Fotóhoz kötött körvonal", "Szelvényhez kötött sáv" });
            anchorPicker.SelectedIndex = 0;
            anchorPicker.SelectionChangeCommitted += (s, e) => CommitAnchorChoice();
            toolTip_Dimensions.SetToolTip(anchorPicker, "Újranormalizáláskor a fotókörvonal képpontjai vagy a sáv szelvény- és oldalhatárai maradnak meg. Sávra váltáskor a körvonal befoglaló téglalapja érvényesül. Ctrl+Z: visszavonás.");
            button_ToggleView.DisplayStyle = ToolStripItemDisplayStyle.ImageAndText;
            button_ToggleView.Image = AppIcons.Get("Top");
            _fitCheck.Image = AppIcons.Get("Fit");
            AppIcons.Set(button_Double, "Dense"); AppIcons.Set(button_Half, "Sparse");
            AppIcons.Set(button_ApplyToAll, "Apply");
            button_ApplyToAll.Text = "Másolás szelvényekre…";
            button_Half.Text = "Méret ½"; button_Double.Text = "Méret ×2";
            button_Half.AccessibleName = "Szakaszhossz és szélesség felezése";
            button_Double.AccessibleName = "Szakaszhossz és szélesség duplázása";
            toolTip_Dimensions.SetToolTip(button_Double, "Szakaszhossz és szélesség kétszerezése");
            toolTip_Dimensions.SetToolTip(button_Half, "Szakaszhossz és szélesség felezése");

            button_SaveAs.Click += (s, e) => SaveProjectAs();
            FormClosing += (s, e) => { if (!e.Cancel) e.Cancel = !ConfirmLeavingProject(); };
            Load += new EventHandler(MainForm_Load);
            FormClosed += MainForm_FormClosed;
        }

        private void MainForm_Load(object sender, EventArgs e)
        {
            int width = Screen.PrimaryScreen.WorkingArea.Width;
            int height = Screen.PrimaryScreen.WorkingArea.Height;
            int dx = 5;
            int dy = 5;

            this.Left = dx;
            this.Top = dy;
            this.Width = width - 2 * dx - 150;
            this.Height = height - 2 * dy;

            Theme.Apply(this);
            combo_Section.ForeColor = Theme.Accent;
            combo_Section.BackColor = Theme.Surface;

            drawingArea.OnDrawingAreaMouseMove += new DrawingArea.MouseMoveEventHandler(drawingArea_OnMouseMove);
            drawingArea.OnCommandStateChanged += new DrawingArea.CommandEventHAndler(drawingArea_OnCommandStateChanged);
            drawingArea.OutlineCompleted += AddDrawnError;
            drawingArea.OutlineProblem += message => label_Coords.Text = message;
            drawingArea.ErrorEditCompleted += drawingArea_ErrorEditCompleted;
            drawingArea.BoundaryEditStarting += () => _beforeBoundaryEdit = CaptureNormalizationState();
            drawingArea.TiltCancelled += () =>
            {
                var restore = _beforeBoundaryEdit;
                _beforeBoundaryEdit = null;
                restore?.Invoke();
            };
            drawingArea.CurveEditCompleted += drawingArea_CurveEditCompleted;

            foreach (ErrorType type in ErrorCatalog.Load())
                AddErrorLayer(type);
            ApplyProjectErrorTypes();

            // errorLayerGroup stays in the left panel (palette); the toolbox is a
            // separate floating editor for the error catalog (code, name, color).
            _errorTypeToolbox = new ErrorTypeToolbox(errorLayerGroup);
            _errorTypeToolbox.CountUsage = CountErrorsWithCode;
            _errorTypeToolbox.IsEnabledInProject = code => _project.IsErrorTypeEnabled(code);
            _errorTypeToolbox.EnabledInProjectChanged += (layer, enabled) =>
            {
                _project.SetErrorTypeEnabled(layer.ErrorCode, enabled);
                ApplyProjectErrorTypes();
            };
            _errorTypeToolbox.UserClosed += (s, e) => _button_ErrorTypes.Checked = false;
            _errorTypeToolbox.TypeAdded += newLayer =>
            {
                WireErrorLayer(newLayer);
                // a type created while working on a project is meant for that project
                _project.SetErrorTypeEnabled(newLayer.ErrorCode, true);
                ApplyProjectErrorTypes();
            };
            _errorTypeToolbox.TypeRemoved += layer =>
            {
                _project.ErrorLayers.Remove(layer);
                drawingArea.ErrorLayers.Remove(layer);
                if (drawingArea.ActualError?.ErrorCode == layer.ErrorCode)
                    drawingArea.Command = 0;
                drawingArea.RenderNeeded = true;
            };
            _errorTypeToolbox.CodeChanged += RemapErrorCode;
            _errorTypeToolbox.CatalogChanged += (s, e) =>
            {
                SaveErrorCatalog();
                drawingArea.RenderNeeded = true;
            };

            _button_ErrorTypes = new ToolStripButton("Hibatípusok")
            {
                Image = AppIcons.Get("Layers"),
                DisplayStyle = ToolStripItemDisplayStyle.ImageAndText,
                AutoToolTip = false,
                ToolTipText = "Projekt hibatípusainak kiválasztása és a hibakatalógus szerkesztése",
                CheckOnClick = true,
            };
            _button_ErrorTypes.CheckedChanged += (s, e) =>
            {
                if (_button_ErrorTypes.Checked)
                {
                    _errorTypeToolbox.Populate();
                    if (!_errorTypeToolbox.Visible)
                    {
                        // Keep the entire toolbox on the owner's monitor, even when
                        // the main window is maximized or close to a screen edge.
                        Rectangle workingArea = Screen.FromControl(this).WorkingArea;
                        _errorTypeToolbox.Size = new Size(
                            Math.Min(_errorTypeToolbox.Width, workingArea.Width),
                            Math.Min(_errorTypeToolbox.Height, workingArea.Height));
                        int x = Right + 4;
                        if (x + _errorTypeToolbox.Width > workingArea.Right)
                            x = Right - _errorTypeToolbox.Width;
                        _errorTypeToolbox.Location = new Point(
                            Math.Clamp(x, workingArea.Left,
                                Math.Max(workingArea.Left, workingArea.Right - _errorTypeToolbox.Width)),
                            Math.Clamp(Top + 80, workingArea.Top,
                                Math.Max(workingArea.Top, workingArea.Bottom - _errorTypeToolbox.Height)));
                    }
                    _errorTypeToolbox.Show(this);
                    _errorTypeToolbox.Activate();
                }
                else
                {
                    _errorTypeToolbox.Hide();
                }
            };

            projectToolStrip.Items.Add(_button_ErrorTypes);
            var layersButton = new Button { Text = "Hibatípusok…", TabIndex = 9,
                Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top };
            AppIcons.Set(layersButton, "Layers");
            layersButton.SetBounds(anchorPicker.Left, anchorPicker.Bottom + 3, anchorPicker.Width,
                Math.Max(20, errorLayerGroup.Top - anchorPicker.Bottom - 6));
            layersButton.Click += (_, _) => _button_ErrorTypes.PerformClick();
            splitContainer1.Panel1.Controls.Add(layersButton);
            toolStrip1.Items.Insert(toolStrip1.Items.IndexOf(button_ToggleView) + 1, _fitCheck);
            foreach (RoadBoundary side in Enum.GetValues<RoadBoundary>())
                _fitCheck.DropDownItems.Add(BoundaryProbe.NameOf(side), AppIcons.Get(side.ToString()), (s, e) => StartFitCheck(side));
            _fitCheck.DropDownItems.Add(new ToolStripSeparator());
            _fitCheck.DropDownItems.Add("Utolsó mentett pont eltávolítása", AppIcons.Get("Remove"), (s, e) =>
            {
                var photo = _project.ActualPhoto;
                if (photo == null || drawingArea.Probe == null) return;
                var side = drawingArea.Probe.Side;
                int index = photo.FitPoints.FindLastIndex(p => p.Side == side);
                if (index < 0) return;
                var removed = photo.FitPoints[index];
                photo.FitPoints.RemoveAt(index);
                RecordOperation(() => photo.FitPoints.Insert(index, removed), () => photo.FitPoints.Remove(removed));
                drawingArea.StartProbe(side);
            });
            drawingArea.FitPointAdded += (photo, point) => RecordOperation(
                () => photo.FitPoints.Remove(point), () => photo.FitPoints.Add(point));
            InitializeReviewMenu();
            InitializeMeasurementsMenu();
            _fitCheck.DropDownItems.Add("Próba befejezése", AppIcons.Get("Stop"), (s, e) => drawingArea.Command = 0);
            drawingArea.InspectionChanged += (s, e) => UpdateCoordinateStatus();
            UpdateControls();
        }

        ErrorLayerControl AddErrorLayer(ErrorType type)
        {
            var layer = new ErrorLayerControl(errorLayerGroup)
            {
                ErrorCode = type.Code,
                LayerName = type.Name,
                LayerColor = type.Color,
                IsVisible = true,
            };
            errorLayerGroup.AddLayer(layer);
            WireErrorLayer(layer);
            return layer;
        }

        void WireErrorLayer(ErrorLayerControl layer)
        {
            layer.LayerColorChanged += (s, e) => drawingArea.RenderNeeded = true;
            layer.OnActionButtonClick += new EventHandler(ErrorLayer_OnActionButtonClick);
            layer.OnVisibleStateChanged += new EventHandler(ErrorLayer_OnVisibleStateChanged);
            layer.OnDeleteButtonClick += new EventHandler(ErrorLayer_OnDeleteButtonClick);
            if (!_project.ErrorLayers.Contains(layer))
                _project.ErrorLayers.Add(layer);
            if (!drawingArea.ErrorLayers.Contains(layer))
                drawingArea.ErrorLayers.Add(layer);
        }

        void SaveErrorCatalog()
        {
            ErrorCatalog.Save(errorLayerGroup.ErrorLayers.Select(l => l.ToErrorType()));
        }

        int CountErrorsWithCode(int code)
        {
            return _project.Photos.Sum(p => p.Errors.Count(e => e.ErrorCode == code));
        }

        /// <summary>Moves every recorded error of <paramref name="oldCode"/> to <paramref name="newCode"/>.</summary>
        void RemapErrorCode(int oldCode, int newCode)
        {
            foreach (PavementPhoto photo in _project.Photos)
                foreach (SurfaceError error in photo.Errors)
                    if (error.ErrorCode == oldCode)
                        error.ErrorCode = newCode;

            if (drawingArea.ActualError != null && drawingArea.ActualError.ErrorCode == oldCode)
                drawingArea.ActualError.ErrorCode = newCode;

            if (_project.ErrorTypeCodes.Remove(oldCode))
                _project.ErrorTypeCodes.Add(newCode);

            // undo/redo entries may hold errors that are not on any photo right now and so
            // still carry the old code; replaying them would resurrect orphaned errors
            ClearEditHistory();
            drawingArea.RenderNeeded = true;
        }

        /// <summary>
        /// Shows in the palette only the types selected for the current project (plus any type
        /// that already has recorded errors), and moves the active type off a hidden one.
        /// </summary>
        void ApplyProjectErrorTypes()
        {
            foreach (ErrorLayerControl layer in errorLayerGroup.ErrorLayers)
                layer.Visible = _project.IsErrorTypeShown(layer.ErrorCode);
            errorLayerGroup.SetEmptyHint(errorLayerGroup.ErrorLayers.Any(l => _project.IsErrorTypeShown(l.ErrorCode))
                ? null
                : "Ehhez a projekthez nincs hibatípus kiválasztva.\n\nA Hibatípusok gombbal pipálja be a használni kívánt típusokat.");

            ErrorLayerControl active = errorLayerGroup.ActiveLayer;
            if (active == null || !_project.IsErrorTypeShown(active.ErrorCode))
            {
                var first = errorLayerGroup.ErrorLayers.FirstOrDefault(l => _project.IsErrorTypeShown(l.ErrorCode));
                if (first != null)
                    errorLayerGroup.SetActiveLayer(first);
                else if (active != null)
                    active.IsActive = false;
            }

            if (drawingArea.ActualError != null && !_project.IsErrorTypeShown(drawingArea.ActualError.ErrorCode))
                drawingArea.Command = 0;
            drawingArea.RenderNeeded = true;
        }

        /// <summary>
        /// Adds a catalog entry for every error code used by the loaded project that the
        /// catalog does not know, so those errors stay visible and editable.
        /// </summary>
        void EnsureLayersForProjectCodes()
        {
            var known = new HashSet<int>(errorLayerGroup.ErrorLayers.Select(l => l.ErrorCode));
            var missing = _project.Photos.SelectMany(p => p.Errors).Select(e => e.ErrorCode)
                .Where(c => !known.Contains(c)).Distinct().OrderBy(c => c).ToList();
            if (missing.Count == 0)
                return;

            foreach (int code in missing)
            {
                var type = ErrorCatalog.Defaults().FirstOrDefault(t => t.Code == code)
                    ?? new ErrorType(code, $"Ismeretlen hibatípus ({code})",
                        ErrorCatalog.SuggestColor(errorLayerGroup.ErrorLayers.Select(l => l.LayerColor)));
                AddErrorLayer(type);
            }
            SaveErrorCatalog();
            _errorTypeToolbox.Populate();

            MessageBox.Show(this,
                "A projekt olyan hibakódokat is tartalmaz, amelyek nem szerepeltek a hibakatalógusban (" +
                string.Join(", ", missing) + "). Ezeket felvettem a katalógusba; a nevük és színük a " +
                "Hibatípusok ablakban módosítható.",
                "Hibakatalógus", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        void ErrorLayer_OnDeleteButtonClick(object sender, EventArgs e)
        {
            ErrorLayerControl layer = sender as ErrorLayerControl;
            errorLayerGroup.SetActiveLayer(layer);
            if (_perspectiveBitmap == null || _project.ActualPhoto?.PerspectiveCorrection.Normalized != true) return;
            drawingArea.ActualError = new SurfaceError();
            drawingArea.ActualError.ErrorCode = layer.ErrorCode;
            layer.IsVisible = true;
            deletionResult = null;
            drawingArea.Command = 11;
            drawingArea.Focus();
            UpdateCoordinateStatus();
        }

        void ErrorLayer_OnVisibleStateChanged(object sender, EventArgs e)
        {
            ErrorLayerControl layer = sender as ErrorLayerControl;
            errorLayerGroup.SetActiveLayer(layer);
            drawingArea.RenderNeeded = true;
        }

        void ErrorLayer_OnActionButtonClick(object sender, EventArgs e)
        {
            ErrorLayerControl layer = sender as ErrorLayerControl;
            errorLayerGroup.SetActiveLayer(layer);
            if (_perspectiveBitmap == null || _project.ActualPhoto?.PerspectiveCorrection.Normalized != true)
            {
                UpdateCoordinateStatus();
                return;
            }
            layer.IsVisible = true;
            drawingArea.Command = 10;
            drawingArea.AreaColor = Color.FromArgb(128, layer.LayerColor.R, layer.LayerColor.G, layer.LayerColor.B);
            drawingArea.ActualError = new SurfaceError { ErrorCode = layer.ErrorCode, Anchor = newErrorAnchor };
            drawingArea.Focus();
            UpdateCoordinateStatus();
        }

        private void AddDrawnError(SurfaceError error)
        {
            var photo = _project.ActualPhoto;
            int index = photo.Errors.Count;
            photo.Errors.Add(error);
            RecordDefectOperation(() => photo.Errors.Remove(error),
                () => photo.Errors.Insert(Math.Min(index, photo.Errors.Count), error));
            drawingArea.Command = 0;
            drawingArea.SelectError(error);
            drawingArea.ActualError = null;
        }

        void drawingArea_OnCommandStateChanged(object sender, CommandEventArgs e)
        {
            if (e.Command == 6 || (e.Command >= 1 && e.Command <= 4 && e.SubCommand == 1))
            {
                if (e.Command == 3 || e.Command == 4)
                {
                    var edge = drawingArea.Lines[e.Command - 1];
                    var points = e.Command == 3 ? drawingArea.LeftEdgeCurvePoints : drawingArea.RightEdgeCurvePoints;
                    points.Clear();
                    // Use the clicked points until both cross-sections are available.
                    var near = edge.P0.Y >= edge.P1.Y ? edge.P0 : edge.P1;
                    var far = edge.P0.Y >= edge.P1.Y ? edge.P1 : edge.P0;
                    points.Add(new Pos(near.X, near.Y));
                    points.Add(new Pos(far.X, far.Y));
                }
                if (e.Command != 6)
                    SnapCurveEndpointsToBoundaries(drawingArea.LeftEdgeCurvePoints, drawingArea.RightEdgeCurvePoints,
                        drawingArea.Lines[1], drawingArea.Lines[0]);
                CompleteBoundaryEdit();
                return;
            }

            if (e.Command == 10)
            {
                if (e.SubCommand == 1)
                {
                    if (!drawingArea.TryGetNewErrorBounds(out SurfaceError addedError))
                    {
                        drawingArea.RenderNeeded = true;
                        return;
                    }

                    AddDrawnError(addedError);
                }
            }

            if (e.Command == 11)
            {
                if (_project.ActualPhoto != null)
                {
                    double startSection = _project.ActualPhoto.Section;
                    SurfaceError deletedError = null;
                    if (drawingArea.ActualError == null || !drawingArea.ErrorLayers.Any(l =>
                        l.ErrorCode == drawingArea.ActualError.ErrorCode && l.IsVisible)) return;
                    foreach (SurfaceError myError in _project.ActualPhoto.Errors.AsEnumerable().Reverse())
                    {
                        if (myError.ErrorCode == drawingArea.ActualError.ErrorCode)
                        {
                            Pos imagePoint = drawingArea.TopViewEnabled
                                ? _project.ActualPhoto.PerspectiveCorrection.GetScreenPosition(
                                    drawingArea.ViewToRealPosition(new Pos(e.MouseX, e.MouseY)))
                                : new Pos(e.MouseX, e.MouseY);
                            if (myError.Contains(_project.ActualPhoto.PerspectiveCorrection, startSection, imagePoint))
                            {
                                deletedError = myError;
                                break;
                            }
                        }
                    }
                    if (deletedError != null)
                    {
                        PavementPhoto photo = _project.ActualPhoto;
                        int index = photo.Errors.IndexOf(deletedError);
                        photo.Errors.Remove(deletedError);
                        RecordDefectOperation(
                            () => photo.Errors.Insert(Math.Min(index, photo.Errors.Count), deletedError),
                            () => photo.Errors.Remove(deletedError));
                        deletionResult = "Jelölés törölve. Ctrl+Z: visszavonás.";
                        drawingArea.RenderNeeded = true;
                    }
                    else deletionResult = "Itt nincs törölhető jelölés ebből a típusból.";
                    UpdateCoordinateStatus();
                }
            }

        }

        void drawingArea_CurveEditCompleted(object sender, CurveEditEventArgs e)
        {
            CompleteBoundaryEdit();
        }

        private void CompleteBoundaryEdit()
        {
            var before = _beforeBoundaryEdit;
            _beforeBoundaryEdit = null;
            MarkPerspectiveDirty();
            if (before != null) RecordOperation(before, CaptureNormalizationState());
        }

        private void SaveCalibrationDraft()
        {
            var photo = _project.ActualPhoto;
            if (photo == null || _loadingCalibration || drawingArea.TopViewEnabled) return;
            photo.Draft = new CalibrationDraft
            {
                Boundaries = drawingArea.Lines.Take(4).Select(CopyLine).ToArray(),
                Left = ClonePoints(drawingArea.LeftEdgeCurvePoints),
                Right = ClonePoints(drawingArea.RightEdgeCurvePoints),
                LengthText = textBox_SectionLength.Text,
                WidthText = textBox_PavementWidth.Text
            };
        }

        private static Line CopyLine(Line line) => CreateLine(new Pos(line.P0.X, line.P0.Y),
            new Pos(line.P1.X, line.P1.Y), line.LineColor, line.LineWidth);

        private static void RestorePoints(List<Pos> target, List<Pos> snapshot)
        {
            target.Clear();
            foreach (Pos point in snapshot)
                target.Add(new Pos(point.X, point.Y));
        }

        /// <summary>
        /// Highlights the Normalize button after a curve edit: the perspective correction and
        /// the top view are stale until the user re-normalizes.
        /// </summary>
        private void MarkPerspectiveDirty()
        {
            if (drawingArea.Probe != null || drawingArea.Command is 10 or 11) drawingArea.Command = 0;
            // Restore photo-coordinate boundary lines before invalidating the model.
            if (drawingArea.TopViewEnabled)
                SetTopView(false);

            if (_project.ActualPhoto != null)
            {
                _project.ActualPhoto.PerspectiveCorrection.Normalized = false;
                _project.ActualPhoto.ReopenAfterGeometryChange();
            }

            if (drawingArea.Lines.Count > 4)
                drawingArea.Lines.RemoveRange(4, drawingArea.Lines.Count - 4);

            drawingArea.ClearErrorSelection();
            SaveCalibrationDraft();
            DisposeTopViewBitmap();
            button_Measure.Enabled = button_ToggleView.Enabled = false;
            button_ToggleView.Checked = false;
            button_Normalize.Checked = false;
            UpdateCoordinateStatus();
            button_Normalize.BackColor = Theme.Warning;
            button_Normalize.ToolTipText = "A szegélyek módosultak — normalizálás szükséges.";
            drawingArea.RenderNeeded = true;
        }

        private void ClearPerspectiveDirty()
        {
            UpdateCoordinateStatus();
            button_Normalize.BackColor = Theme.Surface;
            button_Normalize.ToolTipText = string.Empty;
            button_Normalize.Checked = true;
        }

        void drawingArea_ErrorEditCompleted(object sender, ErrorEditEventArgs e)
        {
            if (e.Before == null || BoundsEqual(e.Before, e.After))
                return;

            SurfaceError error = e.Error;
            SurfaceError before = e.Before.Clone();
            SurfaceError after = e.After.Clone();
            RecordDefectOperation(
                () => error.CopyBoundsFrom(before),
                () => error.CopyBoundsFrom(after));
        }

        void drawingArea_OnMouseMove(object sender, MouseMoveEventArgs e)
        {
            UpdateCoordinateStatus(new Pos(e.MouseX, e.MouseY));
        }

        private void StartFitCheck(RoadBoundary side)
        {
            if (_perspectiveBitmap == null || _project.ActualPhoto?.PerspectiveCorrection.Normalized != true) return;
            if (drawingArea.TopViewEnabled) SetTopView(false);
            drawingArea.StartProbe(side);
            drawingArea.Focus();
        }

        private void ShowCalibrationIssue(CalibrationIssue issue)
        {
            calibrationIssues[_project.ActualPhoto] = issue;
            button_Normalize.ToolTipText = label_Coords.Text = issue.Message;
            RefreshPhotoNotice();
        }

        private void RefreshPhotoNotice()
        {
            var photo = _project.ActualPhoto;
            string message = null;
            CalibrationIssue issue = null;
            if (photo != null && calibrationIssues.TryGetValue(photo, out issue)) message = issue.Message;
            Color BoundaryColor(RoadBoundary side) => issue?.Sides.Contains(side) == true ? Theme.Warning : Color.Empty;
            button_FarDistance.BackColor = BoundaryColor(RoadBoundary.Far);
            button_NearDistance.BackColor = BoundaryColor(RoadBoundary.Near);
            button_LeftEdge.BackColor = BoundaryColor(RoadBoundary.Left);
            button_RightEdge.BackColor = BoundaryColor(RoadBoundary.Right);
            if (!drawingArea.HasPendingEdge) pendingEdgeWarning = false;
            if (pendingEdgeWarning) message = "Az útszélhez kattintson a második pontra. Esc: mégse.";
            if (drawingArea.Command == 11 && drawingArea.ActualError != null)
            {
                string layer = _project.ErrorLayers.FirstOrDefault(l => l.ErrorCode == drawingArea.ActualError.ErrorCode)?.LayerName;
                message = $"Törlési mód · {layer} · Kattintson a törlendő jelölésre. Esc: kilépés. {deletionResult}".TrimEnd();
            }
            if (drawingArea.Command == 5)
                message = $"Szélesség kalibrálása · {textBox_MeasureBase.Text} mm. Jelölje ki a két végpontot ugyanabban a keresztmetszetben. Esc: kilépés.";
            photoNotice.Text = message ?? "";
            photoNotice.Visible = message != null;
        }

        private void UpdateCoordinateStatus(Pos point = null)
        {
            var photo = _project.ActualPhoto;
            if (point == null) { RefreshAssessmentMenu(); RefreshAnchorPicker(); RefreshPhotoNotice(); }
            if (point == null)
                _fitCheck.Enabled = _perspectiveBitmap != null
                    && photo?.PerspectiveCorrection.Normalized == true && photo.PerspectiveCorrection.HasUsableCoordinates;
            var probe = drawingArea.Probe;
            if (probe != null && _fitCheck.Enabled)
            {
                string target = BoundaryProbe.NameOf(probe.Side);
                string detail;
                if (probe.BeyondEndpoint)
                    detail = $"A pont a határvonal végén túl van. Válasszon pontot a kijelölt szakaszon. ({probe.Count} mért pont)";
                else if (probe.Count == 0)
                    detail = "Jelölje a festés közepét vagy az aszfalt szélét több, egymástól távoli pontban.";
                else
                    detail = $"Eltérés {probe.Distance:F1} px  |  {probe.Count} pont, négyzetes középeltérés {probe.Rms:F1} px, maximum {probe.Maximum:F1} px";
                if (probe.Count > 0) detail += $"  |  Rögzítéskori középeltérés {probe.OriginalRms:F1} px";
                if (probe.OutsideCount > 0) detail += $"  |  Határon túli mentett pont: {probe.OutsideCount}";
                label_Coords.Text = $"{photo.PhotoFileName}  |  {target}  |  {detail}  |  Esc: vége";
                return;
            }
            if (photo == null)
                label_Coords.Text = "Nyisson meg egy projektet vagy képmappát.";
            else if (_perspectiveBitmap == null && drawingArea.PavementPhoto == photo && !string.IsNullOrEmpty(_project.ProjectPath))
                label_Coords.Text = $"{photo.PhotoFileName} · A fotó hiányzik vagy nem olvasható.";
            else if (drawingArea.Command is >= 1 and <= 4)
            {
                string guide = drawingArea.Command switch
                {
                    1 => "Távoli határ · Kattintson a távoli keresztszelvényre.",
                    2 => "Közeli határ · Kattintson a közeli keresztszelvényre.",
                    3 => "Bal útszél · " + (drawingArea.HasPendingEdge ? "Kattintson a második pontra." : "Kattintson az első pontra."),
                    _ => "Jobb útszél · " + (drawingArea.HasPendingEdge ? "Kattintson a második pontra." : "Kattintson az első pontra.")
                };
                label_Coords.Text = $"{photo.PhotoFileName}  |  {guide}  |  Esc: mégse";
            }
            else if (!photo.PerspectiveCorrection.Normalized)
                label_Coords.Text = $"{photo.PhotoFileName}  |  A hibajelöléshez állítsa be a határokat és normalizálja a képet.";
            else
            {
                Pos real = point == null ? null : drawingArea.ViewToRealPosition(point);
                label_Coords.Text = real != null && double.IsFinite(real.X + real.Y)
                    ? $"{photo.PhotoFileName}  |  Bal széltől: {real.X:F2} m  |  Szelvény: {photo.Section + real.Y:F2} m"
                    : photo.PhotoFileName;
                if (drawingArea.SelectedError is SurfaceError selected)
                    label_Coords.Text += selected.Anchor == DefectAnchor.Photo
                        ? "  |  Fotóhoz kötve · a körvonal a fotón marad."
                        : "  |  Szelvényhez kötve · a sáv méretei az új rácson is megmaradnak.";
                else if (drawingArea.Command == 10)
                    label_Coords.Text += drawingArea.OutlineVertexCount > 0
                        ? $"  |  {drawingArea.OutlineVertexCount} pont · Kattintás: új csúcs · Enter vagy dupla kattintás: kész · Backspace: javítás · Esc: mégse"
                        : drawingArea.ActualError?.Anchor == DefectAnchor.Photo
                            ? "  |  Húzás: keret · Kattintások: körvonal · Esc: mégse"
                            : "  |  Húzza meg a szelvényhez kötött sávot. Esc: mégse.";
            }
        }

        private void button_FarLine_Click(object sender, EventArgs e)
        {
            drawingArea.Command = 1;
        }

        private void button_NearLine_Click(object sender, EventArgs e)
        {
            drawingArea.Command = 2;
        }

        private void button_LeftLine_Click(object sender, EventArgs e)
        {
            drawingArea.Command = 3;
        }

        private void button_RightLine_Click(object sender, EventArgs e)
        {
            drawingArea.Command = 4;
        }

        void DrawTopViewNet()
        {
            drawingArea.Lines.Clear();
            if (_topViewBitmap == null) return;

            var pc = _project.ActualPhoto.PerspectiveCorrection;
            double nearY = pc.TopViewNearRealY;
            double farY = pc.TopViewFarRealY;
            double w = pc.PavementWidth;

            Pos V(double x, double y) => drawingArea.RealToViewPosition(new Pos(x, y));

            Line MakeLine(Pos p0, Pos p1, Color color, double lw = 1.5)
            {
                var line = new Line();
                line.P0.X = p0.X; line.P0.Y = p0.Y;
                line.P1.X = p1.X; line.P1.Y = p1.Y;
                line.LineColor = color;
                line.LineWidth = lw;
                return line;
            }

            // Border
            drawingArea.Lines.Add(MakeLine(V(0, farY), V(w, farY), Color.LightGreen, 2.0));
            drawingArea.Lines.Add(MakeLine(V(0, nearY), V(w, nearY), Color.LightGreen, 2.0));
            drawingArea.Lines.Add(MakeLine(V(0, nearY), V(0, farY), Color.Pink, 2.0));
            drawingArea.Lines.Add(MakeLine(V(w, nearY), V(w, farY), Color.Pink, 2.0));

            // Vertical grid lines — same real X positions as in perspective view
            double dx = w / pc.ColCount;
            for (int i = 1; i < pc.ColCount; i++)
                drawingArea.Lines.Add(MakeLine(V(i * dx, nearY), V(i * dx, farY), Color.FromArgb(128, 255, 255, 255)));

            // Horizontal grid lines — same real Y positions as in perspective view
            double dy = pc.Length / pc.RowCount;
            for (int i = 1; i < pc.RowCount; i++)
            {
                double y = i * dy;
                if (y >= nearY && y <= farY)
                    drawingArea.Lines.Add(MakeLine(V(0, y), V(w, y), Color.FromArgb(128, 255, 255, 255)));
            }
        }

        void DrawNet()
        {
            drawingArea.Lines.Clear();

            var pc = _project.ActualPhoto.PerspectiveCorrection;
            Line[] lines = pc.GetNet();

            drawingArea.Lines.Add(CreateLine(pc.LeftEdge.P1, pc.RightEdge.P1, Color.LightGreen, 2.0));
            drawingArea.Lines.Add(CreateLine(pc.LeftEdge.P0, pc.RightEdge.P0, Color.LightGreen, 2.0));
            drawingArea.Lines.Add(CreateLine(pc.LeftEdge.P0, pc.LeftEdge.P1, Color.Pink, 2.0));
            drawingArea.Lines.Add(CreateLine(pc.RightEdge.P0, pc.RightEdge.P1, Color.Pink, 2.0));

            // Net lines
            foreach (Line line in lines)
            {
                drawingArea.Lines.Add(line);
            }
        }

        private static Line CreateLine(Pos p0, Pos p1, Color color, double lineWidth)
        {
            return new Line
            {
                P0 = new Pos(p0.X, p0.Y),
                P1 = new Pos(p1.X, p1.Y),
                LineColor = color,
                LineWidth = lineWidth
            };
        }

        private void ImportPhotos()
        {
            using var folderDialog = new FolderBrowserDialog();
            if (folderDialog.ShowDialog(this) != DialogResult.OK) return;
            var incoming = new Project();
            try { incoming.LoadPhotos(folderDialog.SelectedPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, ex.Message, "Képmappa megnyitása", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (incoming.Photos.Count == 0)
            {
                MessageBox.Show(this, "A kiválasztott mappában nincs .jpg fotó.", "Képmappa megnyitása",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!ConfirmLeavingProject()) return;
            ClearEditHistory();
            calibrationIssues.Clear();
            _project = incoming;
            UpdateControls();
            ApplyProjectErrorTypes();
            _errorTypeToolbox.Populate();
            UpdateTitle();
            savedProjectStamp = _project.ContentStamp();
        }

        private bool ConfirmLeavingProject()
        {
            if (savedProjectStamp == null || savedProjectStamp.SequenceEqual(_project.ContentStamp())) return true;
            var answer = MessageBox.Show(this, "Mentse a projekt módosításait?", "Projektváltás vagy bezárás",
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return answer == DialogResult.No;
            return string.IsNullOrEmpty(_project.ProjectFileName) ? SaveProjectAs() : SaveProject(_project.ProjectFileName);
        }

        private bool SaveProject(string fileName)
        {
            try
            {
                _project.Save(fileName);
                savedProjectStamp = _project.ContentStamp();
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                MessageBox.Show(this, ex.Message, "Projekt mentése", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        private void LoadProject()
        {
            using var dialog = new OpenFileDialog();
            dialog.Title = "Projekt megnyitása";
            dialog.Multiselect = false;
            dialog.Filter = "PPR Projektek | *.ppr";

            if (dialog.ShowDialog(this) == DialogResult.OK) OpenProjectFile(dialog.FileName);
        }

        internal void OpenProjectFile(string fileName)
        {
            if (!ConfirmLeavingProject()) return;
            try { _project = Project.Open(fileName); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                MessageBox.Show(this, ex.GetBaseException().Message, "A projekt nem nyitható meg", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            calibrationIssues.Clear();
            ClearEditHistory();
            UpdateTitle();
            UpdateControls();
            EnsureLayersForProjectCodes();
            _project.EnableUsedErrorTypes();
            ApplyProjectErrorTypes();
            _errorTypeToolbox.Populate();
            savedProjectStamp = _project.ContentStamp();
        }

        private bool SaveProjectAs()
        {
            using var dialog = new SaveFileDialog();
            dialog.Title = "Projekt mentése";
            dialog.Filter = "PPR Projektek | *.ppr";

            if (_project.ProjectPath != "")
            {
                if (Directory.Exists(_project.ProjectPath))
                {
                    dialog.InitialDirectory = _project.ProjectPath;
                }
            }

            if (dialog.ShowDialog(this) != DialogResult.OK || !SaveProject(dialog.FileName)) return false;
            UpdateTitle();
            return true;
        }

        private void UpdateTitle()
        {
            if (string.IsNullOrEmpty(_project.ProjectFileName))
            {
                this.Text = "Útburkolat állapot értékelés";
            }
            else
            {
                this.Text = "Útburkolat állapot értékelés - " + _project.ProjectFileName;
                tabControl_Main.SelectTab("tabPage_Rating");
            }
        }

        private void UpdateControls()
        {
            combo_Section.Items.Clear();
            foreach (PavementPhoto myPhoto in _project.Photos)
            {
                combo_Section.Items.Add(myPhoto.PhotoFileName ?? myPhoto.Section.ToString("G15"));
            }
            if (combo_Section.Items.Count > 0)
                combo_Section.SelectedIndex = 0; // SelectedIndexChanged loads the bitmap.
            else
                UpdateDrawing();
        }

        private void UpdateDrawing()
        {
            _loadingCalibration = true;
            try { LoadCurrentDrawing(); }
            finally { _loadingCalibration = false; }
        }

        private void LoadCurrentDrawing()
        {
            _beforeBoundaryEdit = null;
            string fileName = "";
            drawingArea.CancelActiveEdit();
            drawingArea.Command = 0;
            drawingArea.ActualError = null;
            drawingArea.ClearErrorSelection();
            drawingArea.TopViewEnabled = false;
            button_ToggleView.Checked = false;
            button_ToggleView.Text = "Felülnézet";

            if (_project.ActualPhoto != null)
            {
                fileName = GetPhotoFilePath(_project.ActualPhoto);
                // Load and publish the replacement before disposing the current images.
                // DrawingArea may repaint after an Invalidate call, so it must never retain
                // a reference to an already disposed bitmap.
                Bitmap previousPerspectiveBitmap = _perspectiveBitmap;
                Bitmap previousTopViewBitmap = _topViewBitmap;
                Bitmap replacementPerspectiveBitmap = LoadPhotoBitmap(fileName);

                _perspectiveBitmap = replacementPerspectiveBitmap;
                _topViewBitmap = null;
                drawingArea.Photo = _perspectiveBitmap;
                drawingArea.FitImageToView();

                previousTopViewBitmap?.Dispose();
                previousPerspectiveBitmap?.Dispose();
                PrefetchNeighborPhotos();

                drawingArea.PavementPhoto = _project.ActualPhoto;
                drawingArea.LeftEdgeCurvePoints = ClonePoints(_project.ActualPhoto.PerspectiveCorrection.LeftEdgePoints);
                drawingArea.RightEdgeCurvePoints = ClonePoints(_project.ActualPhoto.PerspectiveCorrection.RightEdgePoints);
                if (drawingArea.LeftEdgeCurvePoints.Count < 2)
                    SetCurveFromLine(drawingArea.LeftEdgeCurvePoints, _project.ActualPhoto.PerspectiveCorrection.LeftEdge, _project.ActualPhoto.PerspectiveCorrection.NearDistance, _project.ActualPhoto.PerspectiveCorrection.FarDistance);
                if (drawingArea.RightEdgeCurvePoints.Count < 2)
                    SetCurveFromLine(drawingArea.RightEdgeCurvePoints, _project.ActualPhoto.PerspectiveCorrection.RightEdge, _project.ActualPhoto.PerspectiveCorrection.NearDistance, _project.ActualPhoto.PerspectiveCorrection.FarDistance);

                var pc = _project.ActualPhoto.PerspectiveCorrection;
                var draft = _project.ActualPhoto.Draft;
                if (draft != null || (pc.Normalized && !pc.HasUsableCoordinates)) pc.Normalized = false;
                textBox_PavementWidth.Text = draft?.WidthText ?? pc.PavementWidth.ToString("G15");
                textBox_SectionLength.Text = draft?.LengthText ?? pc.Length.ToString("G15");
                UpdateDimensionWarnings();
                pc.ColCount = ClampGrid(pc.ColCount, numericUpDown_Col, 24);
                pc.RowCount = ClampGrid(pc.RowCount, numericUpDown_Row, 20);
                numericUpDown_Col.Value = pc.ColCount;
                numericUpDown_Row.Value = pc.RowCount;

                // a freshly loaded project starts without layer references
                foreach (ErrorLayerControl myLayer in errorLayerGroup.ErrorLayers)
                {
                    if (!drawingArea.ErrorLayers.Contains(myLayer))
                        drawingArea.ErrorLayers.Add(myLayer);
                    if (!_project.ErrorLayers.Contains(myLayer))
                        _project.ErrorLayers.Add(myLayer);
                }

                if (_project.ActualPhoto.PerspectiveCorrection.Normalized)
                {
                    DrawNet();
                    button_ToggleView.Enabled = true;
                    button_Normalize.Checked = true;
                    button_Normalize.BackColor = Theme.Surface;
                    UpdateRoadModelWarning();
                }
                else
                {
                    drawingArea.ClearLines();
                    if (draft?.Boundaries?.Length == 4 && draft.Boundaries.All(l => l?.P0 != null && l.P1 != null))
                    {
                        drawingArea.Lines.Clear();
                        drawingArea.Lines.AddRange(draft.Boundaries.Select(CopyLine));
                        drawingArea.LeftEdgeCurvePoints = ClonePoints(draft.Left);
                        drawingArea.RightEdgeCurvePoints = ClonePoints(draft.Right);
                    }
                    else if (pc.HasUsableCoordinates)
                    {
                        DrawNet();
                        drawingArea.Lines.RemoveRange(4, drawingArea.Lines.Count - 4);
                    }
                    button_Normalize.BackColor = draft == null ? Theme.Surface : Theme.Warning;
                    button_Normalize.ToolTipText = "Adja meg a két szelvényhatárt és mindkét burkolatszélt, majd normalizáljon.";
                    button_ToggleView.Enabled = false;
                    button_Normalize.Checked = false;
                }
            }
            else
            {
                drawingArea.Photo = null;
                _perspectiveBitmap?.Dispose();
                _perspectiveBitmap = null;
                DisposeTopViewBitmap();
                drawingArea.ClearLines();
                drawingArea.PavementPhoto = null;
                drawingArea.LeftEdgeCurvePoints.Clear();
                drawingArea.RightEdgeCurvePoints.Clear();
                button_ToggleView.Enabled = false;
            }

            bool hasSection = _project.ActualPhoto != null;
            button_Half.Enabled = button_Double.Enabled = button_ApplyToAll.Enabled = hasSection;
            button_SaveProject.Enabled = button_SaveAs.Enabled = hasSection;
            button_ErrorExport.Enabled = button_DrawErrors.Enabled = button_ImportFrodo.Enabled = toolStripButton1.Enabled = hasSection;
            button_Previous.Enabled = combo_Section.SelectedIndex > 0;
            button_Next.Enabled = combo_Section.SelectedIndex + 1 < _project.Photos.Count;
            bool available = _perspectiveBitmap != null;
            button_NearDistance.Enabled = button_FarDistance.Enabled = button_LeftEdge.Enabled = button_RightEdge.Enabled = available;
            button_Normalize.Enabled = available;
            button_Measure.Enabled = button_ToggleView.Enabled = available && _project.ActualPhoto?.PerspectiveCorrection.Normalized == true;
            UpdateCoordinateStatus();
            drawingArea.RenderNeeded = true;
        }

        private static int ClampGrid(int value, NumericUpDown control, int fallback) =>
            Math.Clamp(value <= 0 ? fallback : value, Math.Max(1, (int)control.Minimum), (int)control.Maximum);

        private string GetPhotoFilePath(PavementPhoto photo)
        {
            return _project.ProjectPath + "\\" + photo.PhotoFileName + ".jpg";
        }

        /// <summary>
        /// Uses the prefetched bitmap when the requested file was already loaded in the
        /// background, otherwise loads synchronously.
        /// </summary>
        private Bitmap LoadPhotoBitmap(string fileName)
        {
            lock (_prefetchSync)
            {
                if (_prefetchBitmap != null && _prefetchFileName == fileName)
                {
                    Bitmap bitmap = _prefetchBitmap;
                    _prefetchBitmap = null;
                    _prefetchFileName = null;
                    return bitmap;
                }
            }

            try { return new Bitmap(fileName); }
            catch (Exception ex) when (ex is IOException or ArgumentException or OutOfMemoryException or UnauthorizedAccessException)
            { return null; }
        }

        /// <summary>
        /// Loads the next section's photo in the background so stepping through sections
        /// (Space/PageDown) shows the image instantly.
        /// </summary>
        private void PrefetchNeighborPhotos()
        {
            int nextIndex = combo_Section.SelectedIndex + 1;
            string requested = nextIndex > 0 && nextIndex < _project.Photos.Count
                ? GetPhotoFilePath(_project.Photos[nextIndex]) : null;
            lock (_prefetchSync)
            {
                _requestedPrefetch = requested;
                if (_prefetchRunning || requested == null || requested == _prefetchFileName) return;
                _prefetchRunning = true;
            }
            Task.Run(PrefetchLatest);
        }

        private void PrefetchLatest()
        {
            while (true)
            {
                string fileName;
                lock (_prefetchSync)
                {
                    fileName = _requestedPrefetch;
                    if (fileName == null || fileName == _prefetchFileName)
                    {
                        _prefetchRunning = false;
                        return;
                    }
                }
                Bitmap bitmap = null;
                try { bitmap = new Bitmap(fileName); }
                catch (Exception ex) when (ex is IOException or ArgumentException or OutOfMemoryException or UnauthorizedAccessException)
                {
                    // The foreground loader will show the missing or unreadable photo.
                }
                lock (_prefetchSync)
                {
                    if (_requestedPrefetch != fileName)
                    {
                        bitmap?.Dispose();
                        continue;
                    }
                    _prefetchBitmap?.Dispose();
                    _prefetchBitmap = bitmap;
                    _prefetchFileName = bitmap == null ? null : fileName;
                    _prefetchRunning = false;
                    return;
                }
            }
        }

        private void button_ImportPhotos_Click(object sender, EventArgs e)
        {
            ImportPhotos();
        }

        private void button_OpenProject_Click(object sender, EventArgs e)
        {
            LoadProject();
        }

        private void button_SaveProject_Click(object sender, EventArgs e)
        {
            if (_project.ProjectFileName != "" && File.Exists(_project.ProjectFileName))
            {
                SaveProject(_project.ProjectFileName);
            }
            else
            {
                SaveProjectAs();
            }
        }

        private void button_FarDistance_Click(object sender, EventArgs e)
        {
            drawingArea.Command = 1;
        }

        private void button_NearDistance_Click(object sender, EventArgs e)
        {
            drawingArea.Command = 2;
        }

        private void button_LeftEdge_Click(object sender, EventArgs e)
        {
            drawingArea.Command = 3;
        }

        private void button_RightEdge_Click(object sender, EventArgs e)
        {
            drawingArea.Command = 4;
        }

        private bool CanCalibrateWidth => _perspectiveBitmap != null && !drawingArea.TopViewEnabled
            && _project.ActualPhoto?.PerspectiveCorrection.Normalized == true;

        private void button_Measure_Click(object sender, EventArgs e)
        {
            measurementsMenu.HideDropDown();
            if (_project.ActualPhoto?.PerspectiveCorrection.Normalized != true)
            {
                MessageBox.Show(this, "A szélesség beállítása előtt normalizálja a képet.",
                    "Mérés", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!TryParseDouble(textBox_MeasureBase.Text, out double baseLength)
                || !double.IsFinite(baseLength) || baseLength <= 0)
            {
                MessageBox.Show(this, "Adja meg a keresztirányú bázis pozitív hosszát milliméterben.",
                    "Mérés", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            drawingArea.Command = 5;
            drawingArea.MeasureAction = CalcMeasureLength;
            drawingArea.Focus();
            UpdateCoordinateStatus();
        }

        /// <summary>
        /// Parses user-entered numbers accepting both comma and dot decimal separators,
        /// independent of the Windows locale.
        /// </summary>
        internal static bool TryParseDouble(string text, out double value)
        {
            return double.TryParse(
                (text ?? string.Empty).Trim().Replace(',', '.'),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out value) && double.IsFinite(value);
        }

        void CalcMeasureLength(Pos start, Pos end)
        {
            var correction = _project.ActualPhoto?.PerspectiveCorrection;
            if (correction == null)
                return;
            Pos realStart = drawingArea.ViewToRealPosition(start);
            Pos realEnd = drawingArea.ViewToRealPosition(end);
            bool IsInsideMappedSection(Pos view, Pos real)
            {
                // Curved inverse mapping clamps longitudinal station at the boundaries.
                // Reject points outside them rather than calibrating from clamped values.
                Pos projected = drawingArea.RealToViewPosition(real);
                return Math.Abs(projected.X - view.X) <= 1.0
                    && Math.Abs(projected.Y - view.Y) <= 1.0;
            }
            if (!TryParseDouble(textBox_MeasureBase.Text, out double baseLength)
                || !IsInsideMappedSection(start, realStart) || !IsInsideMappedSection(end, realEnd)
                || !correction.TryCalibrateWidthFromImageReference(
                    drawingArea.TopViewEnabled ? correction.GetScreenPosition(realStart) : start,
                    drawingArea.TopViewEnabled ? correction.GetScreenPosition(realEnd) : end,
                    baseLength / 1000.0, out double width)
                || Math.Round(width, 2) <= 0.0)
            {
                MessageBox.Show(this,
                    "A burkolaton belül, ugyanabban a keresztmetszetben jelölje ki a bázis két különböző pontját. " +
                    "A bázishossz pozitív szám legyen (mm).",
                    "Mérés", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            textBox_PavementWidth.Text = Math.Round(width, 2).ToString("0.00", CultureInfo.CurrentCulture);
            Normalize();
        }

        /// <summary>
        /// Highlights the section length / pavement width fields while they are missing or invalid.
        /// </summary>
        void UpdateDimensionWarnings()
        {
            const string tip = "Adja meg az értéket (m) — enélkül nem lehet normalizálni.";
            foreach (TextBox box in new[] { textBox_SectionLength, textBox_PavementWidth })
            {
                bool ok = TryParseDouble(box.Text, out var value) && value > 0;
                box.BackColor = ok ? Theme.Surface : Theme.Warning;
                toolTip_Dimensions.SetToolTip(box, ok ? string.Empty : tip);
            }
        }

        /// <summary>
        /// Checks that the section length and pavement width are set to positive values;
        /// shows a warning and focuses the offending field otherwise.
        /// </summary>
        bool ValidateNormalizeInputs(out double length, out double width)
        {
            bool lengthOk = TryParseDouble(textBox_SectionLength.Text, out length) && length > 0;
            bool widthOk = TryParseDouble(textBox_PavementWidth.Text, out width) && width > 0;
            if (lengthOk && widthOk)
                return true;

            var missing = new List<string>();
            if (!lengthOk) missing.Add("szakaszhossz");
            if (!widthOk) missing.Add("burkolatszélesség");

            MessageBox.Show(this,
                "A normalizáláshoz meg kell adni a(z) " + string.Join(" és a(z) ", missing) +
                " értékét (pozitív szám, méterben).",
                "Hiányzó adat", MessageBoxButtons.OK, MessageBoxIcon.Warning);

            TextBox target = lengthOk ? textBox_PavementWidth : textBox_SectionLength;
            target.Focus();
            target.SelectAll();
            return false;
        }

        private CalibrationIssue CheckBoundaries()
        {
            RoadBoundary[] sides = { RoadBoundary.Far, RoadBoundary.Near, RoadBoundary.Left, RoadBoundary.Right };
            for (int i = 0; i < sides.Length; i++)
            {
                if (i >= drawingArea.Lines.Count || !IsUsableLine(drawingArea.Lines[i]))
                    return new($"A normalizáláshoz jelölje ki: {BoundaryProbe.NameOf(sides[i])}.", sides[i]);
            }
            var far = drawingArea.Lines[0];
            var near = drawingArea.Lines[1];
            if (near.P0.Y + near.P1.Y <= far.P0.Y + far.P1.Y)
                return new("A közeli határnak a fotón a távoli határ alatt kell lennie. Ellenőrizze a két kijelölést.", RoadBoundary.Near, RoadBoundary.Far);
            return null;
        }

        bool Normalize()
        {
            if (_project.ActualPhoto == null || drawingArea.TopViewEnabled)
                return false;
            if (drawingArea.HasPendingEdge)
            {
                pendingEdgeWarning = true;
                label_Coords.Text = "Az útszél kijelölése folyamatban van. Kattintson a második pontra, vagy nyomjon Esc-et.";
                RefreshPhotoNotice();
                button_Normalize.Checked = _project.ActualPhoto.PerspectiveCorrection.Normalized;
                return false;
            }
            if (!ValidateNormalizeInputs(out var length, out var width))
            {
                ShowCalibrationIssue(new("Adjon meg pozitív szakaszhosszt és burkolatszélességet méterben, majd normalizáljon."));
                return false;
            }
            var problem = CheckBoundaries();
            if (problem != null)
            {
                ShowCalibrationIssue(problem);
                button_Normalize.Checked = _project.ActualPhoto.PerspectiveCorrection.Normalized;
                return false;
            }
            Action restoreBefore = CaptureNormalizationState();
            var previous = _project.ActualPhoto.PerspectiveCorrection;
            var replacement = new PerspectiveCorrection { RowCount = previous.RowCount, ColCount = previous.ColCount };

            Line[] lines = new Line[4];
            for (int i = 0; i < 4; i++)
            {
                lines[i] = drawingArea.Lines[i];
            }

            SnapCurveEndpointsToBoundaries(
                drawingArea.LeftEdgeCurvePoints, drawingArea.RightEdgeCurvePoints,
                drawingArea.Lines[1], drawingArea.Lines[0]);

            if (drawingArea.LeftEdgeCurvePoints.Count >= 2 && drawingArea.RightEdgeCurvePoints.Count >= 2
                && (drawingArea.LeftEdgeCurvePoints[0].X >= drawingArea.RightEdgeCurvePoints[0].X
                    || drawingArea.LeftEdgeCurvePoints[^1].X >= drawingArea.RightEdgeCurvePoints[^1].X))
            {
                restoreBefore();
                ShowCalibrationIssue(new("A bal és jobb útszél felcserélődött vagy keresztezi egymást.", RoadBoundary.Left, RoadBoundary.Right));
                return false;
            }
            if (HasCurvedEdges())
            {
                replacement.NormalizeCurved(
                    drawingArea.LeftEdgeCurvePoints,
                    drawingArea.RightEdgeCurvePoints,
                    length,
                    width);
            }
            else
            {
                if (drawingArea.LeftEdgeCurvePoints.Count == 2)
                {
                    lines[2].P0 = new Pos(drawingArea.LeftEdgeCurvePoints[0].X, drawingArea.LeftEdgeCurvePoints[0].Y);
                    lines[2].P1 = new Pos(drawingArea.LeftEdgeCurvePoints[1].X, drawingArea.LeftEdgeCurvePoints[1].Y);
                }

                if (drawingArea.RightEdgeCurvePoints.Count == 2)
                {
                    lines[3].P0 = new Pos(drawingArea.RightEdgeCurvePoints[0].X, drawingArea.RightEdgeCurvePoints[0].Y);
                    lines[3].P1 = new Pos(drawingArea.RightEdgeCurvePoints[1].X, drawingArea.RightEdgeCurvePoints[1].Y);
                }

                replacement.Normalize(lines, length, width);
            }
            if (!_project.ActualPhoto.TryReplaceCorrection(replacement, out string reason))
            {
                restoreBefore();
                ShowCalibrationIssue(new(reason));
                return false;
            }
            DisposeTopViewBitmap();

            calibrationIssues.Remove(_project.ActualPhoto);
            ClearPerspectiveDirty();
            button_Measure.Enabled = button_ToggleView.Enabled = true;
            UpdateRoadModelWarning();
            DrawNet();

            drawingArea.RenderNeeded = true;
            RecordOperation(restoreBefore, CaptureNormalizationState());
            return true;
        }

        private Action CaptureNormalizationState()
        {
            PavementPhoto photo = _project.ActualPhoto;
            PerspectiveCorrection correction = photo.PerspectiveCorrection;
            bool normalized = correction.Normalized;
            double previousLength = correction.Length, previousWidth = correction.PavementWidth;
            var assessment = photo.Assessment;
            var draft = photo.Draft;
            var errors = photo.Errors.Select(error => (Error: error, Bounds: error.Clone())).ToArray();
            var left = ClonePoints(drawingArea.LeftEdgeCurvePoints);
            var right = ClonePoints(drawingArea.RightEdgeCurvePoints);
            var lines = drawingArea.Lines.Select(CopyLine).ToArray();
            string lengthText = textBox_SectionLength.Text, widthText = textBox_PavementWidth.Text;
            Color buttonColor = button_Normalize.BackColor;
            string tooltip = button_Normalize.ToolTipText;
            calibrationIssues.TryGetValue(photo, out var issue);
            return () =>
            {
                if (drawingArea.TopViewEnabled) SetTopView(false);
                DisposeTopViewBitmap();
                photo.PerspectiveCorrection = correction;
                correction.Length = previousLength; correction.PavementWidth = previousWidth;
                correction.Normalized = normalized;
                photo.Assessment = assessment;
                photo.Draft = draft;
                foreach (var item in errors) item.Error.CopyBoundsFrom(item.Bounds);
                RestorePoints(drawingArea.LeftEdgeCurvePoints, left);
                RestorePoints(drawingArea.RightEdgeCurvePoints, right);
                drawingArea.Lines.Clear();
                drawingArea.Lines.AddRange(lines.Select(CopyLine));
                _loadingCalibration = true;
                try
                {
                    textBox_SectionLength.Text = lengthText;
                    textBox_PavementWidth.Text = widthText;
                }
                finally { _loadingCalibration = false; }
                button_Normalize.Checked = correction.Normalized;
                button_Normalize.BackColor = buttonColor;
                button_Normalize.ToolTipText = tooltip;
                if (issue == null) calibrationIssues.Remove(photo); else calibrationIssues[photo] = issue;
                button_Measure.Enabled = button_ToggleView.Enabled = correction.Normalized;
                UpdateCoordinateStatus();
                drawingArea.ClearErrorSelection();
                drawingArea.RenderNeeded = true;
            };
        }

        private void UpdateRoadModelWarning()
        {
            button_Normalize.ToolTipText = "A háló normalizálva van. Kattintson a határok módosításához.";
            var correction = _project.ActualPhoto?.PerspectiveCorrection;
            if (correction?.Normalized != true || !HasCurvedEdges()) return;
            if (correction.RoadModelVersion == 0)
            {
                button_Normalize.BackColor = Theme.Warning;
                button_Normalize.ToolTipText = "A fénykép a korábbi görbemodellt használja. " +
                    "Az újranormalizálás a rögzített hibákat is automatikusan átvetíti.";
            }
            else if (!correction.UsesMetricRoadPlane)
            {
                button_Normalize.BackColor = Theme.Warning;
                button_Normalize.ToolTipText = "A szélekre nem illeszthető megbízható, állandó szélességű síkbeli modell. " +
                    "A hossz és a terület csak közelítő; ellenőrizze a széleket és a megadott méreteket.";
            }
        }

        private static List<Pos> ClonePoints(List<Pos> points)
        {
            List<Pos> result = new List<Pos>();
            if (points == null || points.Any(p => p == null || !double.IsFinite(p.X) || !double.IsFinite(p.Y)))
                return result;

            foreach (Pos point in points)
                result.Add(new Pos(point.X, point.Y));

            return result;
        }

        private static void SetCurveFromLine(List<Pos> points, Line line, double nearY, double farY)
        {
            if (!IsUsableLine(line))
                return;

            points.Clear();
            points.Add(new Pos(GetLineXAtY(line, nearY), nearY));
            points.Add(new Pos(GetLineXAtY(line, farY), farY));
        }

        private static double GetLineXAtY(Line line, double y)
        {
            double dy = line.P1.Y - line.P0.Y;
            if (Math.Abs(dy) < 1e-9)
                return line.P0.X;

            double amount = (y - line.P0.Y) / dy;
            return line.P0.X + (line.P1.X - line.P0.X) * amount;
        }

        private static void SnapCurveEndpointsToBoundaries(
            List<Pos> leftPoints, List<Pos> rightPoints,
            Line nearBoundary, Line farBoundary)
        {
            foreach (List<Pos> points in new[] { leftPoints, rightPoints })
            {
                if (points == null || points.Count < 2)
                    continue;
                if (points.Count == 2)
                {
                    if (IsUsableLine(nearBoundary) && IsUsableLine(farBoundary))
                    {
                        var edge = new Line { P0 = points[0], P1 = points[1] };
                        if (PerspectiveCorrection.TryGetLineIntersection(nearBoundary, edge, out var a)
                            && PerspectiveCorrection.TryGetLineIntersection(farBoundary, edge, out var b))
                        {
                            points[0] = a;
                            points[1] = b;
                        }
                    }
                    continue;
                }
                if (IsUsableLine(nearBoundary)) MoveEndpointOntoLine(points[0], points[1], nearBoundary);
                if (IsUsableLine(farBoundary)) MoveEndpointOntoLine(points[^1], points[^2], farBoundary);
            }
        }

        /// <summary>
        /// Slides an edge endpoint along its end segment (through <paramref name="neighbor"/>)
        /// until it lies on <paramref name="boundary"/>, so a moved boundary extends or shortens
        /// the edge instead of bending it. Falls back to moving only Y when they are parallel.
        /// </summary>
        private static void MoveEndpointOntoLine(Pos endpoint, Pos neighbor, Line boundary)
        {
            double bx = boundary.P1.X - boundary.P0.X, by = boundary.P1.Y - boundary.P0.Y;
            double ex = endpoint.X - neighbor.X, ey = endpoint.Y - neighbor.Y;
            double determinant = ex * by - ey * bx;
            if (Math.Abs(determinant) > 1e-9)
            {
                double t = ((boundary.P0.X - neighbor.X) * by - (boundary.P0.Y - neighbor.Y) * bx) / determinant;
                double x = neighbor.X + ex * t, y = neighbor.Y + ey * t;
                if (double.IsFinite(x) && double.IsFinite(y) && t > 0)
                {
                    endpoint.X = x;
                    endpoint.Y = y;
                    return;
                }
            }

            endpoint.Y = Math.Abs(bx) > 1e-9
                ? boundary.P0.Y + by * (endpoint.X - boundary.P0.X) / bx
                : boundary.P0.Y;
        }

        private bool HasCurvedEdges()
        {
            return drawingArea.LeftEdgeCurvePoints.Count > 2 || drawingArea.RightEdgeCurvePoints.Count > 2;
        }

        private static bool IsUsableLine(Line line)
        {
            if (line?.P0 == null || line.P1 == null)
                return false;

            double dx = line.P1.X - line.P0.X;
            double dy = line.P1.Y - line.P0.Y;
            return dx * dx + dy * dy > 1e-9;
        }

        private void button_Normalize_Click(object sender, EventArgs e)
        {
            if (drawingArea.HasPendingEdge)
            {
                Normalize();
                return;
            }
            if (_project.ActualPhoto?.PerspectiveCorrection.Normalized == true)
            {
                if (drawingArea.TopViewEnabled) SetTopView(false);
                Action restoreBefore = CaptureNormalizationState();
                drawingArea.Command = 0;
                drawingArea.ClearErrorSelection();
                MarkPerspectiveDirty();
                button_Normalize.ToolTipText = "Szerkessze a közeli és távoli határt, valamint a burkolatszéleket, majd normalizáljon újra.";
                RecordOperation(restoreBefore, CaptureNormalizationState());
                return;
            }
            Normalize();
            button_ToggleView.Enabled = _project.ActualPhoto?.PerspectiveCorrection.Normalized == true;
        }

        private void button_ToggleView_Click(object sender, EventArgs e)
        {
            SetTopView(button_ToggleView.Checked);
        }

        private void SetTopView(bool enabled)
        {
            if (enabled && (_perspectiveBitmap == null || _project.ActualPhoto?.PerspectiveCorrection.Normalized != true))
                enabled = false;

            if (enabled && _topViewBitmap == null)
            {
                try { _topViewBitmap = _project.ActualPhoto.PerspectiveCorrection.CreateTopView(_perspectiveBitmap); }
                catch (Exception ex) when (ex is OutOfMemoryException or ArgumentException or System.Runtime.InteropServices.ExternalException)
                {
                    label_Coords.Text = "A felülnézeti kép nem állítható elő. Ellenőrizze a méreteket.";
                    button_ToggleView.Checked = false;
                    return;
                }
            }

            if (enabled && _topViewBitmap == null)
            {
                button_ToggleView.Checked = false;
                MessageBox.Show(
                    "A felülnézet nem készíthető el. Ellenőrizd, hogy a közeli/távoli határ és mindkét útszél helyesen van kijelölve az aktuális képen.",
                    "Érvénytelen perspektívageometria",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                enabled = false;
            }

            var selected = drawingArea.SelectedError;
            if (drawingArea.TopViewEnabled != enabled)
            {
                drawingArea.CancelActiveEdit();
                drawingArea.Command = 0;
            }
            drawingArea.TopViewEnabled = enabled;
            drawingArea.Photo = enabled ? _topViewBitmap : _perspectiveBitmap;
            drawingArea.FitImageToView();
            if (selected != null && _project.ActualPhoto?.PerspectiveCorrection.Normalized == true
                && _project.ActualPhoto.Errors.Contains(selected))
                drawingArea.SelectError(selected);
            button_ToggleView.Checked = enabled;
            button_ToggleView.Text = enabled ? "Perspektíva" : "Felülnézet";

            button_FarDistance.Enabled = !enabled;
            button_NearDistance.Enabled = !enabled;
            button_LeftEdge.Enabled = !enabled;
            button_RightEdge.Enabled = !enabled;
            // Normalization can also be switched off directly from the top view.
            button_Normalize.Enabled = true;
            button_Measure.Enabled = !enabled && _project.ActualPhoto?.PerspectiveCorrection.Normalized == true;

            if (enabled)
                DrawTopViewNet();
            else if (_project.ActualPhoto?.PerspectiveCorrection.Normalized == true)
                DrawNet();

            drawingArea.RenderNeeded = true;
        }

        private void MainForm_FormClosed(object sender, FormClosedEventArgs e)
        {
            // palette color edits do not go through the toolbox, so persist on exit as well
            SaveErrorCatalog();
            drawingArea.Photo = null;
            _topViewBitmap?.Dispose();
            _perspectiveBitmap?.Dispose();
            lock (_prefetchSync)
            {
                _requestedPrefetch = null;
                _prefetchBitmap?.Dispose();
                _prefetchBitmap = null;
            }
        }

        private void DisposeTopViewBitmap()
        {
            if (ReferenceEquals(drawingArea.Photo, _topViewBitmap))
            {
                drawingArea.TopViewEnabled = false;
                drawingArea.Photo = _perspectiveBitmap;
            }

            _topViewBitmap?.Dispose();
            _topViewBitmap = null;
        }

        private void button_Previous_Click(object sender, EventArgs e)
        {
            PreviousSection();
        }

        private void button_Next_Click(object sender, EventArgs e)
        {
            NextSection();
        }

        private void combo_Section_SelectedIndexChanged(object sender, EventArgs e)
        {
            // Undo history is per photo: curve-edit operations reference the point lists of
            // the section they were recorded on, which are replaced on section change.
            KeepProjectOperations(_undoStack);
            KeepProjectOperations(_redoStack);
            _project.MoveToPhotoAt(combo_Section.SelectedIndex);
            UpdateDrawing();
        }

        private void NextSection()
        {
            if (combo_Section.Items.Count > 0)
            {
                if (combo_Section.SelectedIndex < combo_Section.Items.Count - 1)
                {
                    combo_Section.SelectedIndex++;
                }
            }
        }

        private void PreviousSection()
        {
            if (combo_Section.Items.Count > 0)
            {
                if (combo_Section.SelectedIndex > 0)
                {
                    combo_Section.SelectedIndex--;
                }
            }
        }

        private void MainForm_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyData == (Keys.Control | Keys.S))
            {
                if (_project.ActualPhoto != null) button_SaveProject.PerformClick();
                e.SuppressKeyPress = true;
                return;
            }
            if (textBox_PavementWidth.ContainsFocus || textBox_SectionLength.ContainsFocus
                || textBox_MeasureBase.TextBox.ContainsFocus || numericUpDown_Row.ContainsFocus
                || numericUpDown_Col.ContainsFocus)
                return;
            if (e.Control && e.KeyCode == Keys.Z)
            {
                if (drawingArea.OutlineVertexCount > 0 && !e.Shift)
                    drawingArea.RemoveOutlineVertex();
                else if (e.Shift)
                    Redo();
                else
                    Undo();

                e.SuppressKeyPress = true;
                return;
            }

            if (e.Control && e.KeyCode == Keys.Y)
            {
                Redo();
                e.SuppressKeyPress = true;
                return;
            }

            if (e.Modifiers != Keys.None || anchorPicker.ContainsFocus || combo_Section.ComboBox.ContainsFocus) return;
            if (e.KeyCode == Keys.Space && (errorLayerGroup.ContainsFocus || ActiveControl is ButtonBase)) return;
            switch (e.KeyCode)
            {
                case Keys.Enter when drawingArea.OutlineVertexCount > 0:
                    drawingArea.FinishOutline();
                    e.SuppressKeyPress = true;
                    break;
                case Keys.Back when drawingArea.OutlineVertexCount > 0:
                    drawingArea.RemoveOutlineVertex();
                    e.SuppressKeyPress = true;
                    break;
                case Keys.Escape:
                    drawingArea.CancelActiveEdit();
                    drawingArea.Command = 0;
                    UpdateCoordinateStatus();
                    break;
                case Keys.Delete: DeleteSelectedError(); break;
                case Keys.PageDown:
                case Keys.Space: NextSection(); break;
                case Keys.PageUp: PreviousSection(); break;
                case Keys.B: button_LeftEdge.PerformClick(); break;
                case Keys.J: button_RightEdge.PerformClick(); break;
                case Keys.T: button_FarDistance.PerformClick(); break;
                case Keys.K: button_NearDistance.PerformClick(); break;
                case Keys.M when CanCalibrateWidth: button_Measure_Click(this, EventArgs.Empty); break;
                default: return;
            }
            e.SuppressKeyPress = true;
        }

        private void button_FirstNonNormalized_Click(object sender, EventArgs e)
        {
            int photoIndex = _project.Photos.FindIndex(photo => !photo.PerspectiveCorrection.Normalized);
            if (photoIndex >= 0)
                combo_Section.SelectedIndex = photoIndex;
        }

        private void UpdateNet()
        {
            if (_project.ActualPhoto?.PerspectiveCorrection.Normalized == true)
            {
                if (drawingArea.TopViewEnabled) DrawTopViewNet();
                else DrawNet();
            }
            drawingArea.RenderNeeded = true;
        }

        private void textBox_SectionLength_TextChanged(object sender, EventArgs e)
        {
            ApplyDimensionText(textBox_SectionLength, c => c.Length, (c, v) => c.Length = v);
        }

        private void textBox_PavementWidth_TextChanged(object sender, EventArgs e)
        {
            ApplyDimensionText(textBox_PavementWidth, c => c.PavementWidth, (c, v) => c.PavementWidth = v);
        }

        /// <summary>
        /// Takes a typed section length / pavement width. While the photo has recorded errors,
        /// the current geometry is what locates them on the photo, so it must not change under
        /// them: the photo is only marked for re-normalization, and <see cref="Normalize"/>
        /// applies the new value and reprojects the errors.
        /// </summary>
        private void ApplyDimensionText(TextBox box, Func<PerspectiveCorrection, double> get,
            Action<PerspectiveCorrection, double> set)
        {
            UpdateDimensionWarnings();
            if (_loadingCalibration) return;
            var photo = _project.ActualPhoto;
            if (photo == null) return;
            var pc = photo.PerspectiveCorrection;
            bool valid = TryParseDouble(box.Text, out double value) && value > 0;
            if (valid && get(pc) == value && photo.Draft == null) return;
            if (pc.HasUsableCoordinates)
            {
                if (pc.Normalized) MarkPerspectiveDirty();
                else SaveCalibrationDraft();
            }
            else
            {
                if (valid) set(pc, value);
                SaveCalibrationDraft();
            }
            drawingArea.RenderNeeded = true;
        }

        private void numericUpDown_Col_ValueChanged(object sender, EventArgs e)
        {
            if (!_loadingCalibration && _project.ActualPhoto != null)
            {
                int tempValue = _project.ActualPhoto.PerspectiveCorrection.ColCount;

                if ((int)numericUpDown_Col.Value != tempValue)
                {
                    _project.ActualPhoto.PerspectiveCorrection.ColCount = (int)numericUpDown_Col.Value;
                    UpdateNet();
                }
            }
        }

        private void numericUpDown_Row_ValueChanged(object sender, EventArgs e)
        {
            if (!_loadingCalibration && _project.ActualPhoto != null)
            {
                int tempValue = _project.ActualPhoto.PerspectiveCorrection.RowCount;

                if ((int)numericUpDown_Row.Value != tempValue)
                {
                    _project.ActualPhoto.PerspectiveCorrection.RowCount = (int)numericUpDown_Row.Value;
                    UpdateNet();
                }
            }
        }

        /// <summary>
        /// Warns when some photos have no section length / pavement width; their rows are
        /// exported as zero. Returns false if the user cancels the export.
        /// </summary>
        bool ConfirmExportWithMissingDimensions()
        {
            var photos = _project.PhotosWithoutDimensions();
            if (photos.Count == 0)
                return true;

            var list = string.Join(", ", photos.Take(10).Select(p => p.Section.ToString("0.00")));
            if (photos.Count > 10)
                list += $" … (összesen {photos.Count})";

            return MessageBox.Show(this,
                "Az alábbi szelvényeknél nincs megadva a szakaszhossz vagy a burkolatszélesség, " +
                "ezért ezekre a szelvényekre nincs számítható hibaterület.\n\n" + list +
                "\n\nFolytatja az exportot?",
                "Hiányzó adat", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;
        }

        private void button_ErrorExport_Click(object sender, EventArgs e)
        {
            ExportReport("Hibaterületek exportálása", "hibateruletek.txt", _project.ExportErrors);
        }

        private void ExportReport(string title, string name, Action<string> export)
        {
            if (!ConfirmExportWithMissingDimensions()) return;
            using var dialog = new SaveFileDialog
            {
                Title = $"{title} · Lezárt szelvények: {_project.Photos.Count(p => p.Assessment == AssessmentState.Closed)}/{_project.Photos.Count}",
                FileName = name, Filter = "Szövegfájlok (*.txt)|*.txt", DefaultExt = "txt"
            };
            if (Directory.Exists(_project.ProjectPath)) dialog.InitialDirectory = _project.ProjectPath;
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                export(dialog.FileName);
                label_Coords.Text = $"Elmentve: {dialog.FileName}";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                MessageBox.Show(this, ex.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void button_ImportFrodo_Click(object sender, EventArgs e)
        {
            using var dialog = new OpenFileDialog();
            dialog.Title = "FRODO log fájl importálása";
            dialog.Multiselect = false;
            dialog.Filter = "FRODO Log File | *.log";

            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                _project.ImportFRODO(dialog.FileName);
                EnsureLayersForProjectCodes();
                _project.EnableUsedErrorTypes();
                ApplyProjectErrorTypes();
                drawingArea.RenderNeeded = true;
                UpdateCoordinateStatus();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                MessageBox.Show(this, ex.Message, dialog.Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void button_Half_Click(object sender, EventArgs e)
        {
            ScaleSection(0.5);
        }

        private void button_Double_Click(object sender, EventArgs e)
        {
            ScaleSection(2.0);
        }

        private void ScaleSection(double scale)
        {
            var photo = _project.ActualPhoto;
            if (photo == null || !ValidateNormalizeInputs(out double length, out double width)) return;
            length *= scale;
            width *= scale;
            if (!PerspectiveCorrection.ValidDimensions(length, width)) return;
            if (drawingArea.TopViewEnabled) SetTopView(false);
            var before = CaptureNormalizationState();
            var pc = photo.PerspectiveCorrection;
            if (pc.Normalized)
            {
                if (!photo.TryReplaceCorrection(pc.WithDimensions(length, width), out string reason))
                {
                    label_Coords.Text = reason;
                    return;
                }
                DisposeTopViewBitmap();
                DrawNet();
            }
            else if (!pc.HasUsableCoordinates)
            {
                // Imported road rectangles have no source calibration to reproject.
                pc.Length = length;
                pc.PavementWidth = width;
                foreach (var error in photo.Errors.Where(e => e.Anchor == DefectAnchor.Photo))
                {
                    error.Left *= scale; error.Right *= scale;
                    error.StartSection = photo.Section + scale * (error.StartSection - photo.Section);
                    error.EndSection = photo.Section + scale * (error.EndSection - photo.Section);
                }
                photo.ReopenAfterGeometryChange();
            }
            _loadingCalibration = true;
            try
            {
                textBox_PavementWidth.Text = width.ToString("G15");
                textBox_SectionLength.Text = length.ToString("G15");
            }
            finally { _loadingCalibration = false; }
            if (!pc.Normalized) SaveCalibrationDraft();
            UpdateCoordinateStatus();
            UpdateRoadModelWarning();
            RecordOperation(before, CaptureNormalizationState());
        }

        private void button_PhotoRename_Click(object sender, EventArgs e)
        {
            var form = new RenameForm();
            form.Show();
        }

        private void button_DrawErrors_Click(object sender, EventArgs e)
        {
            try { _project.RenderErrorsToBitmap(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException
                or System.Runtime.InteropServices.ExternalException)
            { MessageBox.Show(this, ex.Message, "Jelölt képek exportja", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        private void toolStripButton1_Click(object sender, EventArgs e)
        {
            ExportReport("Javítási technológia exportálása", "techno.txt", _project.ExportTechnology);
        }

        private void DeleteSelectedError()
        {
            SurfaceError error = drawingArea.SelectedError;
            PavementPhoto photo = _project.ActualPhoto;
            if (error == null || photo == null)
                return;

            int index = photo.Errors.IndexOf(error);
            if (index < 0)
                return;

            photo.Errors.RemoveAt(index);
            drawingArea.ClearErrorSelection();
            RecordDefectOperation(
                () => photo.Errors.Insert(Math.Min(index, photo.Errors.Count), error),
                () => photo.Errors.Remove(error));
        }

        private void RecordOperation(Action undo, Action redo)
        {
            _undoStack.Push(new EditOperation(undo, redo));
            _redoStack.Clear();
            drawingArea.RenderNeeded = true;
        }

        private static void KeepProjectOperations(Stack<EditOperation> history)
        {
            var applicable = history.TakeWhile(op => op.AcrossSections).Reverse().ToArray();
            history.Clear();
            foreach (var operation in applicable) history.Push(operation);
        }

        private void ClearEditHistory()
        {
            _undoStack.Clear();
            _redoStack.Clear();
            drawingArea.ClearErrorSelection();
        }

        private void Undo()
        {
            if (drawingArea.Probe != null) drawingArea.Command = 0;
            if (_undoStack.Count == 0)
                return;

            EditOperation operation = _undoStack.Pop();
            deletionResult = null;
            operation.Undo();
            UpdateCoordinateStatus();
            _redoStack.Push(operation);
            drawingArea.ClearErrorSelection();
            drawingArea.RenderNeeded = true;
        }

        private void Redo()
        {
            if (drawingArea.Probe != null) drawingArea.Command = 0;
            if (_redoStack.Count == 0)
                return;

            EditOperation operation = _redoStack.Pop();
            deletionResult = null;
            operation.Redo();
            UpdateCoordinateStatus();
            _undoStack.Push(operation);
            drawingArea.ClearErrorSelection();
            drawingArea.RenderNeeded = true;
        }

        private static bool BoundsEqual(SurfaceError first, SurfaceError second)
        {
            const double tolerance = 1e-9;
            return Math.Abs(first.Left - second.Left) < tolerance
                && Math.Abs(first.Right - second.Right) < tolerance
                && Math.Abs(first.StartSection - second.StartSection) < tolerance
                && Math.Abs(first.EndSection - second.EndSection) < tolerance
                && ((first.ImageOutline == null && second.ImageOutline == null)
                    || (first.ImageOutline != null && second.ImageOutline != null
                        && first.ImageOutline.Count == second.ImageOutline.Count
                        && first.ImageOutline.Zip(second.ImageOutline, (a, b) =>
                            Math.Abs(a.X - b.X) < tolerance && Math.Abs(a.Y - b.Y) < tolerance).All(equal => equal)));
        }

        private sealed class EditOperation
        {
            public Action Undo { get; }
            public Action Redo { get; }
            public bool AcrossSections { get; init; }

            public EditOperation(Action undo, Action redo)
            {
                Undo = undo;
                Redo = redo;
            }
        }
    }
}
