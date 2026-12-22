//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Controls.Media;
using Telegram.Native;
using Telegram.Native.Controls;
using Telegram.Navigation;
using Telegram.Services;
using Telegram.Streams;
using Telegram.Td.Api;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Media;

namespace Telegram.Controls.Chats
{
    public partial class ChatBackgroundPresenter : ControlEx
    {
        private IClientService _clientService;

        private ChatBackgroundPattern _pattern;
        private string _patternPath;
        private Sticker _symbol;
        private Sticker _model;
        private string _wallpaperPath;
        private bool _wallpaperBlurred;

        private Background _background;
        private bool _vector = false;
        private bool _negative = false;
        private float _intensity = 1;

        private int _backgroundId;
        private BackgroundFill _backgroundFill;

        private ChatTheme _theme;

        private bool _thumbnail;
        private long _fileToken;

        private double _rasterizationScale;
        private float _patternHeight;
        private bool _patternLoading;
        private int _patternRequest;

        private float _arrangedHeight;

        // UpdateSource was called before the template was applied, or while unloaded, and the
        // source is applied once both hold.
        private bool _pending;
        private bool _templateApplied;

        private AnimatedImage Symbol;
        private AnimatedImage Model;

        public ChatBackgroundPresenter()
        {
            DefaultStyleKey = typeof(ChatBackgroundPresenter);
        }

        protected override void OnApplyTemplate()
        {
            Symbol = GetTemplateChild(nameof(Symbol)) as AnimatedImage;
            Model = GetTemplateChild(nameof(Model)) as AnimatedImage;

            _templateApplied = true;

            if (_pending && IsDisconnected is false)
            {
                UpdateSource(_clientService, _background, _thumbnail, _theme);
            }
        }

        protected override void OnLoaded()
        {
            if (_pending && _templateApplied)
            {
                UpdateSource(_clientService, _background, _thumbnail, _theme);
            }
        }

        protected override void OnUnloaded()
        {
            UpdateManager.Unsubscribe(this, ref _fileToken);

            // Drops a pattern still drawing, and makes the reload draw it again.
            _patternRequest++;
            _patternLoading = false;
            _pattern?.Dispose();
            _pattern = null;
            _patternPath = null;
            _wallpaperPath = null;
            _symbol = null;
            _model = null;

            if (_tiledBrush != null)
            {
                _tiledBrush.OnDisconnected();
                _tiledBrush = null;

                _root.Children.Remove(_tiledVisual);
                _tiledVisual = null;
            }

            _modelVisual?.Children.RemoveAll();

            CancelWallpaperLoad();
            HideScrim();

            RetireWallpaper();
            ReleaseLayers();

            if (Symbol != null)
            {
                Symbol.Source = null;
                Model.Source = null;
            }

            Background = null;

            _pending = _background != null;
        }

        // Tall chats need the pattern drawn taller. Heights are rounded up to a step, so a resize
        // redraws it only when crossing one, and composition shrinks it by at most one step.
        private const float PatternHeightStep = 128;

        // The default pattern's height (1440x2960 at a quarter). Others come shorter, some far
        // shorter, and are grown to this so every pattern keeps about the same density.
        private const float PatternMinimumHeight = 740;

        private float GetPatternHeight()
        {
            if (_arrangedHeight <= 0)
            {
                return 0;
            }

            return Math.Max(PatternMinimumHeight, MathF.Ceiling(_arrangedHeight / PatternHeightStep) * PatternHeightStep);
        }

        // Takes the actual height, not the step. Growing past the render always redraws it, but
        // shrinking keeps it for a quarter step more, so a height resting on a step boundary does
        // not flip between the two renders.
        private bool IsSameResolution(float height)
        {
            height = Math.Max(height, PatternMinimumHeight);

            // Up to its own height, or the minimum, a pattern is drawn at that size whatever the
            // chat's height, so no height there needs a redraw.
            var natural = Math.Max(_pattern?.RenderSize.Y ?? 0, PatternMinimumHeight);
            if (height <= natural && _patternHeight <= natural)
            {
                return true;
            }

            return height <= _patternHeight && height > _patternHeight - PatternHeightStep * 1.25f;
        }

        private float GetZoom(ChatBackgroundPattern pattern)
        {
            var height = pattern?.RenderSize.Y ?? 0;
            var minimumHeight = _thumbnail ? 0 : PatternMinimumHeight;
            return height > 0 ? Math.Max(1, Math.Max(_arrangedHeight, minimumHeight) / height) : 1;
        }

        // The one place that notices both a new height and a new scale: a scale change invalidates
        // the whole layout tree, so it arrives here too. ActualHeight is not updated until after
        // this pass, hence _arrangedHeight.
        protected override Windows.Foundation.Size ArrangeOverride(Windows.Foundation.Size finalSize)
        {
            var size = base.ArrangeOverride(finalSize);
            _arrangedWidth = (float)finalSize.Width;
            _arrangedHeight = (float)finalSize.Height;

            UpdateClip();

            if (_tiledBrush != null)
            {
                _tiledBrush.Zoom = GetZoom(_tiledBrush.Pattern);
                _tiledBrush.UpdateZoom();
            }

            // Layout runs before Loaded, and OnLoaded draws a pending source itself.
            if (_vector && _pending is false && _background?.Type is BackgroundTypePattern pattern && _background.Document?.DocumentValue is File file && file.Local.IsDownloadingCompleted)
            {
                var scale = XamlRoot.RasterizationScale;
                if (_patternPath != file.Local.Path || _rasterizationScale != scale || !IsSameResolution(_arrangedHeight))
                {
                    UpdatePattern(pattern, file, scale);
                }
            }

            return size;
        }

        private ChatBackgroundBrush _tiledBrush;

        public void Next()
        {
            if (_tiledBrush is ChatBackgroundBrush tiledBrush)
            {
                tiledBrush.Next();
            }
        }

        public void Previous()
        {
            if (_tiledBrush is ChatBackgroundBrush tiledBrush)
            {
                tiledBrush.Previous();
            }
        }

        public void UpdateSource(IClientService clientService, Background background, bool thumbnail, ChatTheme theme = null)
        {
            UpdateManager.Unsubscribe(this, ref _fileToken);

            // UpdateFile passes no client service, and the reload needs one to resume a download.
            _clientService = clientService ?? _clientService;
            _background = background;
            _theme = theme;

            if (!_templateApplied || IsDisconnected)
            {
                _thumbnail = thumbnail;
                _pending = true;
                return;
            }

            _pending = false;

            if (background.Type is BackgroundTypeFill typeFill)
            {
                _negative = false;
                _intensity = 1;
                _backgroundFill = typeFill.Fill;

                _pattern?.Dispose();
                _pattern = null;
                _patternPath = null;
                _wallpaperPath = null;

                _model = null;
                _symbol = null;
                UpdateModel();

                _backgroundId = 0;
                _thumbnail = false;
                _vector = false;

                Background = null; //typeFill.ToBrush(0);

                ClearWallpaper();
                UpdateTiledBrush(true);
            }
            else if (background.Type is BackgroundTypePattern typePattern)
            {
                _negative = typePattern.IsInverted;
                _intensity = typePattern.Intensity / 100f;
                _backgroundFill = typePattern.Fill;

                _wallpaperPath = null;

                //if (clear)
                {
                    Background = _negative ? new SolidColorBrush(Colors.Black) : null; // typePattern.ToBrush(0);
                }

                ClearWallpaper();

                var file = background.Document.DocumentValue;
                if (thumbnail && background.Document.Thumbnail != null)
                {
                    file = background.Document.Thumbnail.File;
                }
                else
                {
                    thumbnail = false;
                }

                _backgroundId = file.Id;
                _thumbnail = thumbnail;
                _vector = thumbnail is false && background.Document.MimeType == "application/x-tgwallpattern";

                if (ApiInfo.IsPackagedRelease)
                {
                    Debug.Assert(XamlRoot != null);
                }

                UpdatePattern(typePattern, file, XamlRoot.RasterizationScale);

                if (clientService != null && !file.Local.IsDownloadingCompleted)
                {
                    if (file.Local.CanBeDownloaded && !file.Local.IsDownloadingActive)
                    {
                        clientService.DownloadFile(file.Id, 16);
                    }

                    UpdateManager.Subscribe(this, clientService, file, ref _fileToken, UpdateFile, true);
                }
            }
            else if (background.Type is BackgroundTypeWallpaper typeWallpaper)
            {
                _negative = false;
                _intensity = 1;
                _backgroundFill = null;

                // Background is left alone: an inverted pattern fading out above the photo is drawn
                // over its black.
                RetireTiledBrush();

                _model = null;
                _symbol = null;
                UpdateModel();

                var file = background.Document.DocumentValue;
                if (thumbnail && background.Document.Thumbnail != null)
                {
                    file = background.Document.Thumbnail.File;
                }
                else
                {
                    thumbnail = false;
                }

                _backgroundId = file.Id;
                _thumbnail = thumbnail;
                _vector = false;

                if (file.Local.IsDownloadingCompleted)
                {
                    UpdateWallpaper(file, typeWallpaper.IsBlurred);
                }
                else if (clientService != null)
                {
                    if (file.Local.CanBeDownloaded && !file.Local.IsDownloadingActive)
                    {
                        clientService.DownloadFile(file.Id, 16);
                    }

                    UpdateManager.Subscribe(this, clientService, file, ref _fileToken, UpdateFile, true);
                }
            }
            else if (background.Type is BackgroundTypeChatTheme typeChatTheme)
            {
                if (clientService.TryGetEmojiChatTheme(typeChatTheme.ThemeName, out EmojiChatTheme emoji))
                {
                    // TODO: support light/dark changed
                    background = ActualTheme == ElementTheme.Light
                        ? emoji.LightSettings.Background
                        : emoji.DarkSettings.Background;

                    UpdateSource(clientService, background, thumbnail, null);
                    return;
                }
            }
        }

        // For a colour picker, which changes the fill many times a second: recolours what is on
        // screen with no transition and no pattern reload. Fails, changing nothing that
        // UpdateSource would not set again, when anything but the fill or intensity differs.
        public bool TryUpdateFill(Background background)
        {
            if (_tiledBrush == null || _background == null || _patternLoading)
            {
                return false;
            }

            BackgroundFill fill;
            float intensity;
            bool negative;

            if (background.Type is BackgroundTypeFill typeFill && _background.Type is BackgroundTypeFill)
            {
                fill = typeFill.Fill;
                intensity = 1;
                negative = false;
            }
            else if (background.Type is BackgroundTypePattern typePattern && _background.Type is BackgroundTypePattern && _pattern != null && background.Document?.DocumentValue.Id == _background.Document?.DocumentValue.Id)
            {
                fill = typePattern.Fill;
                intensity = typePattern.Intensity / 100f;
                negative = typePattern.IsInverted;
            }
            else
            {
                return false;
            }

            if (negative != _negative)
            {
                return false;
            }

            _tiledBrush.Fill = fill;
            _tiledBrush.Intensity = intensity;

            if (_tiledBrush.TryUpdateFill() is false)
            {
                return false;
            }

            _background = background;
            _backgroundFill = fill;
            _intensity = intensity;

            if (_modelVisual != null)
            {
                _modelVisual.Opacity = intensity;
            }

            return true;
        }

        private void UpdateWallpaper(File file, bool blurred)
        {
            if (_wallpaperPath != file.Local.Path || _wallpaperBlurred != blurred)
            {
                _wallpaperPath = file.Local.Path;
                _wallpaperBlurred = blurred;

                LoadWallpaper(file.Local.Path, blurred, true);
            }
        }

        private void UpdatePattern(BackgroundTypePattern pattern, File file, double scale)
        {
            if (_theme is ChatThemeGift gift)
            {
                UpdatePattern(pattern, file, scale, gift.GiftTheme.Gift.Symbol.Sticker, gift.GiftTheme.Gift.Model.Sticker);
            }
            else
            {
                UpdatePattern(pattern, file, scale, null, null);
            }
        }

        // _patternPath, _rasterizationScale, _patternHeight, _symbol and _model describe the latest
        // render requested, which may still be drawing while _pattern holds the previous one.
        private async void UpdatePattern(BackgroundTypePattern pattern, File file, double scale, Sticker symbol, Sticker model)
        {
            if (_tiledBrush == null)
            {
                CreateTiledBrush();
            }

            if (_vector is false)
            {
                symbol = null;
                model = null;
            }

            var height = _vector ? GetPatternHeight() : 0;
            var redraw = _patternPath == file.Local.Path && _symbol?.Id == symbol?.Id && _model?.Id == model?.Id;

            if (redraw && _rasterizationScale == scale && IsSameResolution(_vector ? _arrangedHeight : 0))
            {
                if (_patternLoading is false && _pattern != null)
                {
                    UpdateTiledBrush(true);
                    return;
                }
                else if (_patternLoading)
                {
                    return;
                }
            }

            // Only the resolution changed, and nothing is drawing: the pattern on screen is redrawn
            // into its own surface, rather than a second one allocated for it.
            if (redraw && _vector && _patternLoading is false && _pattern != null && height > 0 && _pattern.Resize(scale, height))
            {
                _rasterizationScale = scale;
                _patternHeight = height;

                UpdateTiledBrush(true);
                return;
            }

            // The pattern stays on screen until the one replacing it is drawn.
            if (redraw is false || _pattern == null)
            {
                UpdateTiledBrush(false);
            }

            // Drawn once the control has a height to cover; OnSizeChanged comes back for it.
            if (file.Local.IsDownloadingCompleted && (height > 0 || _vector is false))
            {
                var request = ++_patternRequest;

                _patternPath = file.Local.Path;
                _rasterizationScale = scale;
                _patternHeight = height;
                _patternLoading = true;
                _symbol = symbol;
                _model = model;

                var loaded = _vector
                    ? await Direct2D.LoadPatternBitmapAsync(file, _intensity, _negative, scale, height)
                    : await Direct2D.LoadBitmapAsync(file);

                // A newer request owns _patternLoading, and will show its own result.
                if (request != _patternRequest)
                {
                    loaded?.Dispose();
                    return;
                }

                _patternLoading = false;

                if (_backgroundId != file.Id || IsDisconnected)
                {
                    // Otherwise returning to this file would take _pattern, a different one, as its render.
                    _patternPath = null;
                    loaded?.Dispose();
                    return;
                }

                _pattern?.Dispose();
                _pattern = loaded;

                void handler(LoadedImageSurface s, LoadedImageSourceLoadCompletedEventArgs args)
                {
                    s.LoadCompleted -= handler;

                    if (_backgroundId == file.Id && request == _patternRequest && !IsDisconnected)
                    {
                        UpdateTiledBrush(true);
                    }
                    // TODO: Dispose here shouldn't be needed
                    //else
                    //{
                    //    s.Dispose();
                    //}
                }

                if (_pattern != null)
                {
                    if (_pattern.Surface is LoadedImageSurface surface)
                    {
                        surface.LoadCompleted += handler;
                    }
                    else
                    {
                        UpdateTiledBrush(true);
                    }
                }
            }
        }

        private void UpdateTiledBrush(bool show)
        {
            if (Symbol != null)
            {
                Symbol.Source = DelayedFileSource.FromSticker(_clientService, _symbol);
                Model.Source = DelayedFileSource.FromSticker(_clientService, _model);
            }

            if (show)
            {
                if (_tiledBrush is ChatBackgroundBrush tiledBrush)
                {
                    tiledBrush.Pattern = _pattern;
                    tiledBrush.Fill = _backgroundFill;
                    tiledBrush.Symbol = Symbol;
                    tiledBrush.Model = UpdateModel();
                    tiledBrush.Intensity = _intensity;
                    tiledBrush.IsNegative = _negative;
                    tiledBrush.Zoom = GetZoom(_pattern);

                    tiledBrush.Update();
                }
                else
                {
                    CreateTiledBrush();
                }
            }
            else if (_tiledBrush is ChatBackgroundBrush tiledBrush)
            {
                // The new pattern may still be downloading, but its fill is already known.
                tiledBrush.Pattern = null;
                tiledBrush.Fill = _backgroundFill;
                tiledBrush.IsNegative = _negative;
                tiledBrush.Update();
            }
        }

        private void CreateTiledBrush()
        {
            _tiledBrush = new ChatBackgroundBrush
            {
                Pattern = _pattern,
                Fill = _backgroundFill,
                Symbol = Symbol,
                Model = UpdateModel(),
                Intensity = _intensity,
                IsNegative = _negative,
                Zoom = GetZoom(_pattern),
            };

            _tiledVisual = _tiledBrush.Visual;
            Root.Children.InsertAtBottom(_tiledVisual);
        }

        private ContainerVisual _root;
        private Visual _tiledVisual;

        // An element hosts a single child visual, so the brush and the gift model share this one
        // rather than each setting their own, which detached whichever was there before.
        private ContainerVisual Root
        {
            get
            {
                if (_root == null)
                {
                    _root = BootStrapper.Current.Compositor.CreateContainerVisual();
                    _root.RelativeSizeAdjustment = Vector2.One;

                    ElementCompositionPreview.SetElementChildVisual(this, _root);
                    UpdateClip();
                }

                return _root;
            }
        }

        private float _arrangedWidth;
        private CompositionRoundedRectangleGeometry _clip;
        private Vector2 _clipSize;
        private float _clipRadius;

        // The template's grid clips to CornerRadius only what is drawn inside it, and Root sits on
        // the presenter itself, above the grid. Every presenter rounds its four corners alike.
        private void UpdateClip()
        {
            if (_root == null)
            {
                return;
            }

            var radius = (float)CornerRadius.TopLeft;

            if (radius <= 0)
            {
                if (_clip != null)
                {
                    _root.Clip = null;
                    _clip = null;
                    _clipSize = default;
                    _clipRadius = 0;
                }

                return;
            }

            if (_clip == null)
            {
                var compositor = BootStrapper.Current.Compositor;

                _clip = compositor.CreateRoundedRectangleGeometry();
                _root.Clip = compositor.CreateGeometricClip(_clip);
            }

            var size = new Vector2(_arrangedWidth, _arrangedHeight);

            if (_clipSize != size || _clipRadius != radius)
            {
                _clipSize = size;
                _clipRadius = radius;

                _clip.Size = size;
                _clip.CornerRadius = new Vector2(radius, radius);
            }
        }

        private ContainerVisual _modelVisual;

        private ChatBackgroundSymbol UpdateModel()
        {
            if (_pattern == null || _model == null)
            {
                _modelVisual?.Children.RemoveAll();
                return default;
            }

            if (_modelVisual == null)
            {
                _modelVisual = BootStrapper.Current.Compositor.CreateContainerVisual();
                _modelVisual.RelativeSizeAdjustment = Vector2.One;

                Root.Children.InsertAtTop(_modelVisual);
            }
            else
            {
                _modelVisual.Children.RemoveAll();
            }

            _modelVisual.Opacity = _intensity;

            var logical = _pattern.RenderSize * GetZoom(_pattern);
            var physical = _pattern.RenderPhysicalSize;
            var factor = logical / physical;

            if (logical.X <= 0)
            {
                return default;
            }

            // The same single row ChatBackgroundBrush draws, starting at the left edge.
            var columns = (int)MathF.Ceiling(ActualSize.X / logical.X);

            var topBound = 48 * 3;
            var bottomBound = ActualSize.Y - 48 * 2;
            var rightBound = ActualSize.X;

            var available = new List<ChatBackgroundSymbol>(_pattern.Symbols.Count * columns);

            for (int x = 0; x < columns; x++)
            {
                var offsetX = logical.X * x;

                for (int i = 0; i < _pattern.Symbols.Count; i++)
                {
                    var temp = _pattern.Symbols[i];

                    var size = temp.Size * factor;
                    var offset = new Vector2(offsetX + temp.Offset.X * factor.X, temp.Offset.Y * factor.Y);

                    if (offset.Y < topBound || offset.Y + size.Y > bottomBound || offset.X < 0 || offset.X + size.X > rightBound)
                    {
                        continue;
                    }

                    available.Add(new ChatBackgroundSymbol
                    {
                        Size = size,
                        Offset = offset,
                        RotationAngle = temp.RotationAngle
                    });
                }
            }

            if (available.Count == 0)
            {
                return default;
            }

            var index = new Random().Next(0, available.Count);
            var pattern = available[index];

            var compositor = BootStrapper.Current.Compositor;
            var visual = ElementComposition.GetElementVisual(Model);

            var sprite = compositor.CreateRedirectVisual(visual);
            sprite.Size = pattern.Size;
            sprite.Offset = new Vector3(pattern.Offset, 0);
            sprite.RotationAngle = pattern.RotationAngle;

            Model.Width = sprite.Size.X;
            Model.Height = sprite.Size.Y;
            Model.FrameSize = sprite.Size.ToSize();
            Model.LoopCount = 1;
            Model.Play();

            _modelVisual.Children.InsertAtTop(sprite);

            return pattern;
        }

        private async void LoadWallpaper(string path, bool blurred, bool wallpaper)
        {
            // Otherwise a load this one replaces could still finish, and show, in the meantime.
            CancelWallpaperLoad();

            var load = _wallpaperLoad = new WallpaperLoad();

            // By its URI, as BitmapImage loads it: no storage broker, and no copy of the whole file
            // into a buffer, which loading from a stream makes.
            if (wallpaper && blurred is false)
            {
                load.Wallpaper = LoadedImageSurface.StartLoadFromUri(UriEx.ToLocal(path));
                load.Wallpaper.LoadCompleted += OnWallpaperLoadCompleted;
                load.Remaining++;
            }

            if ((wallpaper && blurred) || _scrimEnabled)
            {
                var density = (float)(XamlRoot?.RasterizationScale ?? 1);
                var scrim = _scrimEnabled;

                WallpaperBitmaps bitmaps;

                try
                {
                    bitmaps = await Task.Run(() => WallpaperBitmaps.LoadAsync(path, wallpaper && blurred, scrim, density));
                }
                catch
                {
                    bitmaps = null;
                }

                // Cancelled, unloading included, while decoding.
                if (load != _wallpaperLoad)
                {
                    bitmaps?.Dispose();
                    return;
                }

                load.Bitmaps = bitmaps;

                if (bitmaps?.Wallpaper != null)
                {
                    load.Wallpaper = LoadedImageSurface.StartLoadFromStream(bitmaps.Wallpaper);
                    load.Wallpaper.LoadCompleted += OnWallpaperLoadCompleted;
                    load.Remaining++;
                }

                if (bitmaps?.Scrim != null)
                {
                    load.Scrim = LoadedImageSurface.StartLoadFromStream(bitmaps.Scrim);
                    load.Scrim.LoadCompleted += OnWallpaperLoadCompleted;
                    load.Remaining++;
                }
            }

            load.Started = true;

            if (load.Remaining == 0)
            {
                CompleteWallpaperLoad(load);
            }
        }

        // Retires what is on screen as the background changes: it stays, under nothing, until the
        // layer replacing it can draw, and then fades out above it.
        private readonly struct BackgroundLayer
        {
            public readonly Visual Visual;
            public readonly ChatBackgroundBrush Brush;
            public readonly ChatBackgroundPattern Pattern;
            public readonly LoadedImageSurface Surface;
            public readonly CompositionScopedBatch Batch;

            public BackgroundLayer(Visual visual, ChatBackgroundBrush brush, ChatBackgroundPattern pattern, LoadedImageSurface surface, CompositionScopedBatch batch = null)
            {
                Visual = visual;
                Brush = brush;
                Pattern = pattern;
                Surface = surface;
                Batch = batch;
            }
        }

        private readonly List<BackgroundLayer> _outgoing = new();
        private readonly Queue<BackgroundLayer> _fading = new();

        // The pattern goes with the brush: the brush draws from its surface until it is released.
        private void RetireTiledBrush()
        {
            if (_tiledBrush != null)
            {
                _outgoing.Add(new BackgroundLayer(_tiledVisual, _tiledBrush, _pattern, null));

                _tiledBrush = null;
                _tiledVisual = null;
            }
            else
            {
                _pattern?.Dispose();
            }

            _pattern = null;
            _patternPath = null;
        }

        private void RetireWallpaper()
        {
            if (_wallpaperVisual != null)
            {
                _outgoing.Add(new BackgroundLayer(_wallpaperVisual, null, null, _wallpaperSurface));

                _wallpaperVisual = null;
                _wallpaperSurface = null;
            }

            _wallpaperShown = false;
        }

        // New layers are inserted at the bottom of Root, so whatever is retired is above them.
        private void FadeOutRetired()
        {
            if (_outgoing.Count == 0)
            {
                return;
            }

            var compositor = BootStrapper.Current.Compositor;

            // The brush's own fade, so a change between fills and one to or from a photo look alike.
            var animation = compositor.CreateScalarKeyFrameAnimation();
            animation.InsertKeyFrame(0, 1);
            animation.InsertKeyFrame(1, 0);

            foreach (var layer in _outgoing)
            {
                var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
                layer.Visual.StartAnimation("Opacity", animation);
                batch.End();
                batch.Completed += OnLayerFadeCompleted;

                _fading.Enqueue(new BackgroundLayer(layer.Visual, layer.Brush, layer.Pattern, layer.Surface, batch));
            }

            _outgoing.Clear();
        }

        private void OnLayerFadeCompleted(object sender, CompositionBatchCompletedEventArgs args)
        {
            // Every fade runs for the same duration, so they complete in the order they started.
            if (_fading.Count > 0)
            {
                ReleaseLayer(_fading.Dequeue());
            }
        }

        private void ReleaseLayer(BackgroundLayer layer)
        {
            if (layer.Batch != null)
            {
                layer.Batch.Completed -= OnLayerFadeCompleted;
            }

            _root?.Children.Remove(layer.Visual);

            if (layer.Brush != null)
            {
                layer.Brush.OnDisconnected();
            }
            else if (layer.Visual is SpriteVisual sprite)
            {
                sprite.Brush?.Dispose();
                sprite.Dispose();
            }

            layer.Pattern?.Dispose();
            layer.Surface?.Dispose();
        }

        private void ReleaseLayers()
        {
            foreach (var layer in _outgoing)
            {
                ReleaseLayer(layer);
            }

            _outgoing.Clear();

            while (_fading.Count > 0)
            {
                ReleaseLayer(_fading.Dequeue());
            }
        }

        // In composition rather than the presenter's Background, which draws nothing between being
        // given a new image and decoding it, and has no way to fade from what it showed before.
        private SpriteVisual _wallpaperVisual;
        private LoadedImageSurface _wallpaperSurface;
        private bool _wallpaperShown;

        private void ShowWallpaper(LoadedImageSurface surface)
        {
            RetireWallpaper();

            var compositor = BootStrapper.Current.Compositor;

            var brush = compositor.CreateSurfaceBrush(surface);
            brush.Stretch = CompositionStretch.UniformToFill;
            brush.HorizontalAlignmentRatio = 0.5f;
            brush.VerticalAlignmentRatio = 0.5f;

            _wallpaperVisual = compositor.CreateSpriteVisual();
            _wallpaperVisual.Brush = brush;
            _wallpaperVisual.RelativeSizeAdjustment = Vector2.One;
            _wallpaperSurface = surface;
            _wallpaperShown = true;

            Root.Children.InsertAtBottom(_wallpaperVisual);

            FadeOutRetired();
        }

        // Drops a load still running, and fades the photo and the copy the scrims took from it.
        private void ClearWallpaper()
        {
            CancelWallpaperLoad();
            HideScrim();

            RetireWallpaper();
            FadeOutRetired();
        }

        private bool _scrimEnabled;

        /// <summary>
        /// Whether scrims are drawn over this background, and a photo needs <see cref="ScrimVisual"/>.
        /// </summary>
        public bool IsScrimEnabled
        {
            get => _scrimEnabled;
            set
            {
                if (_scrimEnabled == value)
                {
                    return;
                }

                _scrimEnabled = value;

                if (value && _wallpaperPath != null)
                {
                    LoadWallpaper(_wallpaperPath, _wallpaperBlurred, _wallpaperShown is false);
                }
                else if (value is false)
                {
                    HideScrim();
                }
            }
        }

        // The photo and its copy for the scrims, decoded together so that they change together.
        private sealed class WallpaperLoad
        {
            public WallpaperBitmaps Bitmaps;

            public LoadedImageSurface Wallpaper;
            public LoadedImageSurface Scrim;

            public bool WallpaperLoaded;
            public bool ScrimLoaded;

            // A sharp photo starts loading before the copy is decoded, and can finish first.
            public bool Started;
            public int Remaining;
        }

        private WallpaperLoad _wallpaperLoad;

        private void CancelWallpaperLoad()
        {
            var load = _wallpaperLoad;
            if (load == null)
            {
                return;
            }

            _wallpaperLoad = null;

            if (load.Wallpaper != null)
            {
                load.Wallpaper.LoadCompleted -= OnWallpaperLoadCompleted;
                load.Wallpaper.Dispose();
            }

            if (load.Scrim != null)
            {
                load.Scrim.LoadCompleted -= OnWallpaperLoadCompleted;
                load.Scrim.Dispose();
            }

            load.Bitmaps?.Dispose();
        }

        private void OnWallpaperLoadCompleted(LoadedImageSurface sender, LoadedImageSourceLoadCompletedEventArgs args)
        {
            var load = _wallpaperLoad;
            if (load == null || (sender != load.Wallpaper && sender != load.Scrim))
            {
                return;
            }

            sender.LoadCompleted -= OnWallpaperLoadCompleted;

            if (sender == load.Wallpaper)
            {
                load.WallpaperLoaded = args.Status == LoadedImageSourceLoadStatus.Success;
            }
            else
            {
                load.ScrimLoaded = args.Status == LoadedImageSourceLoadStatus.Success;
            }

            if (--load.Remaining == 0 && load.Started)
            {
                CompleteWallpaperLoad(load);
            }
        }

        private void CompleteWallpaperLoad(WallpaperLoad load)
        {
            _wallpaperLoad = null;
            load.Bitmaps?.Dispose();

            // A photo that fails to decode leaves what was there before on screen.
            if (load.WallpaperLoaded)
            {
                ShowWallpaper(load.Wallpaper);
            }
            else
            {
                load.Wallpaper?.Dispose();
            }

            if (load.ScrimLoaded && _scrimEnabled)
            {
                ShowScrim(load.Scrim);
            }
            else
            {
                load.Scrim?.Dispose();
                HideScrim();
            }
        }

        // In the presenter's child visual, which has the presenter's origin and size: a XAML child of
        // the template's grid would be laid out inside its border, and rounded there, off the
        // rectangle the scrims take their offsets from.
        private ContainerVisual _scrimHost;
        private ContainerVisual _scrimVisual;
        private SpriteVisual _scrimDim;
        private SpriteVisual _scrimPhoto;
        private CompositionSurfaceBrush _scrimBrush;
        private bool _scrimVisible;

        /// <summary>
        /// Stands in for a photo under a scrim: the photo's detail at the scrim's strength would hide
        /// what is under it, so the scrim mirrors a copy blurred down to its colours instead. Null
        /// for every other background, whose scrims mirror the background itself.
        /// </summary>
        public Visual ScrimVisual => _scrimVisible ? _scrimVisual : null;

        public event EventHandler ScrimVisualChanged;

        private void ShowScrim(LoadedImageSurface surface)
        {
            if (_scrimHost == null)
            {
                var compositor = BootStrapper.Current.Compositor;

                _scrimBrush = compositor.CreateSurfaceBrush();
                _scrimBrush.Stretch = CompositionStretch.UniformToFill;
                _scrimBrush.HorizontalAlignmentRatio = 0.5f;
                _scrimBrush.VerticalAlignmentRatio = 0.5f;

                // Shown only while the presenter is dimmed, when ChatBackgroundControl paints black
                // behind it: the dimming is the photo's opacity over this.
                _scrimDim = compositor.CreateSpriteVisual();
                _scrimDim.Brush = compositor.CreateColorBrush(Colors.Black);
                _scrimDim.RelativeSizeAdjustment = Vector2.One;

                _scrimPhoto = compositor.CreateSpriteVisual();
                _scrimPhoto.Brush = _scrimBrush;
                _scrimPhoto.RelativeSizeAdjustment = Vector2.One;

                _scrimVisual = compositor.CreateContainerVisual();
                _scrimVisual.RelativeSizeAdjustment = Vector2.One;
                _scrimVisual.Children.InsertAtTop(_scrimDim);
                _scrimVisual.Children.InsertAtTop(_scrimPhoto);

                // Out of sight, but drawn: a VisualSurface renders its source on its own, whatever
                // the opacity of the visuals above it.
                _scrimHost = compositor.CreateContainerVisual();
                _scrimHost.RelativeSizeAdjustment = Vector2.One;
                _scrimHost.Opacity = 0;
                _scrimHost.Children.InsertAtTop(_scrimVisual);

                Root.Children.InsertAtBottom(_scrimHost);
            }

            var previous = _scrimBrush.Surface as LoadedImageSurface;

            _scrimBrush.Surface = surface;
            _scrimVisible = true;

            previous?.Dispose();

            UpdateScrimOpacity();

            ScrimVisualChanged?.Invoke(this, EventArgs.Empty);
        }

        private void HideScrim()
        {
            if (_scrimVisible)
            {
                var previous = _scrimBrush.Surface as LoadedImageSurface;

                _scrimBrush.Surface = null;
                _scrimVisible = false;

                previous?.Dispose();

                ScrimVisualChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <summary>
        /// Carries the presenter's opacity into the copy, which is drawn on its own and so does not
        /// inherit it.
        /// </summary>
        public void UpdateScrimOpacity()
        {
            if (_scrimHost != null)
            {
                _scrimPhoto.Opacity = (float)Opacity;
                _scrimDim.IsVisible = Opacity < 1;
            }
        }

        private void UpdateFile(File file)
        {
            if (file.Id == _backgroundId && IsConnected)
            {
                UpdateSource(null, _background, _thumbnail, _theme);
            }
        }
    }

    /// <summary>
    /// The blurred copies of a photo wallpaper: the one shown when the wallpaper is set to blurred,
    /// and the far smaller one a scrim mirrors.
    /// </summary>
    internal sealed class WallpaperBitmaps
    {
        private WallpaperBitmaps(IRandomAccessStream wallpaper, IRandomAccessStream scrim)
        {
            Wallpaper = wallpaper;
            Scrim = scrim;
        }

        /// <summary>
        /// A bitmap for a <see cref="LoadedImageSurface"/>, null unless the blurred photo was asked for.
        /// </summary>
        public readonly IRandomAccessStream Wallpaper;

        /// <summary>
        /// A bitmap for a <see cref="LoadedImageSurface"/>, null unless scrims were asked for.
        /// </summary>
        public readonly IRandomAccessStream Scrim;

        public void Dispose()
        {
            Wallpaper?.Dispose();
            Scrim?.Dispose();
        }

        public static async Task<WallpaperBitmaps> LoadAsync(string path, bool blurred, bool scrim, float density)
        {
            var file = await FileItem.GetFileFromPathAsync(path);

            using var stream = await file.OpenReadAsync();
            var decoder = await BitmapDecoder.CreateAsync(stream);

            var width = (int)decoder.OrientedPixelWidth;
            var height = (int)decoder.OrientedPixelHeight;

            if (width <= 0 || height <= 0)
            {
                return null;
            }

            IRandomAccessStream image = null;
            IRandomAccessStream copy = null;

            try
            {
                if (blurred)
                {
                    // The longer side drawn at 450 and blurred by 12, whatever the photo's resolution.
                    // A smaller one, a thumbnail, is blurred at its own size, by as much for its size.
                    var longest = Math.Min(450, Math.Max(width, height));
                    var wallpaperWidth = height > width ? Round((float)longest * width / height) : longest;
                    var wallpaperHeight = height > width ? longest : Round((float)longest * height / width);

                    using var bitmap = await DecodeAsync(decoder, wallpaperWidth, wallpaperHeight, BitmapInterpolationMode.Linear);
                    Direct2DDevice.Blur(bitmap, ToSigma(12) * longest / 450f);

                    image = await EncodeAsync(bitmap);
                }

                if (scrim)
                {
                    // From the file even under a blurred wallpaper: the copy's own blur is several
                    // times wider than the wallpaper's, and leaves nothing of the difference.
                    GetScrimSize(width, height, density, out int scrimWidth, out int scrimHeight);

                    using var bitmap = await DecodeAsync(decoder, scrimWidth, scrimHeight, BitmapInterpolationMode.NearestNeighbor);
                    Direct2DDevice.Blur(bitmap, ToSigma(Math.Max(10, Math.Max(scrimWidth, scrimHeight) / 150)));

                    copy = await EncodeAsync(bitmap);
                }
            }
            catch
            {
                image?.Dispose();
                copy?.Dispose();
                throw;
            }

            return new WallpaperBitmaps(image, copy);
        }

        // The radii are a stack blur's, a triangular kernel, whose variance is r (r + 2) / 6; the
        // native blur takes a Gaussian's standard deviation.
        private static float ToSigma(int radius)
        {
            return MathF.Sqrt(radius * (radius + 2) / 6f);
        }

        private static async Task<IRandomAccessStream> EncodeAsync(SoftwareBitmap bitmap)
        {
            var stream = new InMemoryRandomAccessStream();

            try
            {
                // A BMP keeps alpha only with the V5 header, and only from straight pixels: otherwise
                // a transparent pixel is written as opaque black.
                using var straight = SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight);

                var options = new BitmapPropertySet
                {
                    { "EnableV5Header32bppBGRA", new BitmapTypedValue(true, Windows.Foundation.PropertyType.Boolean) }
                };

                // Uncompressed: it is decoded once, straight away, and never stored.
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.BmpEncoderId, stream, options);
                encoder.SetSoftwareBitmap(straight);

                await encoder.FlushAsync();

                stream.Seek(0);
                return stream;
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        // At most 90 by 120, so that once it is stretched back over the chat the blur below is tens
        // of pixels wide and only the photo's colours are left. The 20 is a floor in physical pixels.
        private static void GetScrimSize(int width, int height, float density, out int scrimWidth, out int scrimHeight)
        {
            var scale = Math.Max(width / 90f, height / 120f);
            var floor = MathF.Ceiling(20 * density);

            scrimWidth = (int)Math.Max(floor, width / scale);
            scrimHeight = (int)Math.Max(floor * height / width, height / scale);
        }

        private static int Round(float value)
        {
            return (int)MathF.Floor(value + 0.5f);
        }

        private static async Task<SoftwareBitmap> DecodeAsync(BitmapDecoder decoder, int width, int height, BitmapInterpolationMode interpolation)
        {
            // The transform scales the frame as stored, before the orientation turns it.
            var rotated = decoder.OrientedPixelWidth != decoder.PixelWidth;

            var transform = new BitmapTransform
            {
                ScaledWidth = (uint)(rotated ? height : width),
                ScaledHeight = (uint)(rotated ? width : height),
                InterpolationMode = interpolation
            };

            return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
        }
    }
}
