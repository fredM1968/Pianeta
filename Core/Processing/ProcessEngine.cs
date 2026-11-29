using Pianeta.Core.Stacking;
using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Pianeta.Core.Processing {

    /// <summary>Réglages du traitement (jalon T1), gardés dans le profil NINA d'une séance à l'autre.</summary>
    internal sealed class ProcessSettings {
        /// <summary>Décalage appliqué au rouge et au bleu pour les poser sur le vert (dispersion atmosphérique), en pixels.</summary>
        public double ShiftRx, ShiftRy, ShiftBx, ShiftBy;
        /// <summary>Balance : gains du rouge et du bleu (vert = 1).</summary>
        public double GainR = 1, GainB = 1;
        /// <summary>Renforcement ajouté à chaque couche d'ondelettes (1,5 = +150 %).</summary>
        public double[] Gains = (double[])DefaultGains.Clone();
        /// <summary>Seuil de bruit de chaque couche, en écarts-types du bruit.</summary>
        public double[] Denoise = (double[])DefaultDenoise.Clone();
        /// <summary>Ondelettes sur la luminance seulement : le bruit coloré n'est pas renforcé.</summary>
        public bool LuminanceOnly = true;
        /// <summary>Flou des couleurs (px) : efface le bruit coloré sans toucher aux détails de la luminance.</summary>
        public double ChromaBlur = DefaultChromaBlur;
        /// <summary>1.3.1 : 180 % au départ. Avec la balance neutre, Fred a trouvé le bon aspect entre 170 et 195 %
        /// (115 %, puis 130 %, donnaient des couleurs pâles à côté d'AstroSurface).</summary>
        public double Saturation = DefaultSaturation;
        public double Black = 0, White = 1, Gamma = 1;

        // Jalon T2 : déconvolution (Richardson-Lucy) avant les ondelettes
        public bool Deconv;
        /// <summary>Flou de la turbulence, largeur à mi-hauteur (px).</summary>
        public double DeconvFwhm = 6;
        public int DeconvIterations = 30;
        /// <summary>F/D effectif et taille des pixels : échantillonnage de la figure d'Airy.</summary>
        public double DeconvFocalRatio = 30;
        public double DeconvPixelUm = 3.75;
        /// <summary>Obstruction centrale (diamètre du secondaire / diamètre du primaire).</summary>
        public double DeconvObstruction = 0.34;
        /// <summary>Bruit retiré avant la déconvolution : seuil de la couche 1 (σ), puis 2/3, 1/3 et 1/6 pour les couches 2 à 4.</summary>
        public double DeconvPreDenoise = 3;
        /// <summary>
        /// 1.9.0 : filtre de Wiener, une passe, après Richardson-Lucy s'il y en a : tache optique (F/D, pixels, obstruction)
        /// élargie d'un flou gaussien (largeur à mi-hauteur, px) ; force f : constante K = 10^−(1+f).
        /// </summary>
        public bool Wiener;
        public double WienerFwhm = 4;
        public double WienerForce = 2;

        // Jalon T5 : finitions, après le traitement et avant les niveaux (0 : sans effet)
        /// <summary>Bord du disque : part de l'assombrissement vers le bord retirée (0 à 1).</summary>
        public double FinishLimb;
        /// <summary>Contraste local (CLAHE) : force (0 à 1), rayon des tuiles (px), limite de contraste.</summary>
        public double FinishLocal, FinishLocalRadius = 64, FinishLocalLimit = 2;
        /// <summary>Compression des grandes échelles : force (0 à 1) et nombre de couches (échelle 2^n px).</summary>
        public double FinishHdr;
        public int FinishHdrLayers = 5;
        /// <summary>1.7.1 : satellites et fond du ciel : part du renforcement (déconvolution, ondelettes) retirée hors de la
        /// planète (0 à 1 ; 1 au départ).</summary>
        public double FinishMoons = 1;

        /// <summary>Ondelettes conseillées après la déconvolution : elle a déjà fait l'essentiel du renforcement.</summary>
        public static readonly double[] DeconvGains = { 0, 0.5, 1.0, 0.8, 0.3, 0 };
        public static readonly double[] DeconvDenoise = { 1.5, 1, 0.5, 0, 0, 0 };

        /// <summary>Valeurs de départ réglées le 25/11/2026 sur les empilements de Jupiter de Fred (F/30, ASI224MC).</summary>
        public static readonly double[] DefaultGains = { 0, 1.5, 3.0, 2.0, 0.5, 0 };
        public static readonly double[] DefaultDenoise = { 3, 2, 1, 0.5, 0, 0 };
        public const double DefaultSaturation = 1.8;
        public const double DefaultChromaBlur = 1.5;

        public ProcessSettings Clone() {
            var c = (ProcessSettings)MemberwiseClone();
            c.Gains = (double[])Gains.Clone();
            c.Denoise = (double[])Denoise.Clone();
            return c;
        }

        /// <summary>Texte gardé dans le profil : « clé=valeur » séparés par des points-virgules.</summary>
        public string Serialize() {
            var inv = CultureInfo.InvariantCulture;
            string Arr(double[] a) => string.Join(",", a.Select(v => v.ToString("0.###", inv)));
            return string.Join(";",
                "g=" + Arr(Gains), "d=" + Arr(Denoise), "lum=" + (LuminanceOnly ? 1 : 0),
                "chroma=" + ChromaBlur.ToString("0.###", inv), "sat=" + Saturation.ToString("0.###", inv),
                "gamma=" + Gamma.ToString("0.###", inv),
                "dc=" + (Deconv ? 1 : 0), "dfw=" + DeconvFwhm.ToString("0.###", inv), "dit=" + DeconvIterations.ToString(inv),
                "dfd=" + DeconvFocalRatio.ToString("0.###", inv), "dpx=" + DeconvPixelUm.ToString("0.###", inv),
                "dob=" + DeconvObstruction.ToString("0.###", inv), "dpre=" + DeconvPreDenoise.ToString("0.###", inv),
                "wn=" + (Wiener ? 1 : 0), "wfw=" + WienerFwhm.ToString("0.###", inv), "wfo=" + WienerForce.ToString("0.###", inv),
                "fl=" + FinishLimb.ToString("0.###", inv), "fc=" + FinishLocal.ToString("0.###", inv),
                "fcr=" + FinishLocalRadius.ToString("0.###", inv), "fcl=" + FinishLocalLimit.ToString("0.###", inv),
                "fh=" + FinishHdr.ToString("0.###", inv), "fhl=" + FinishHdrLayers.ToString(inv),
                "fm=" + FinishMoons.ToString("0.###", inv));
        }

        /// <summary>Réglages lus dans le profil ; les valeurs propres à une image (balance, décalages, niveaux) n'y sont pas.</summary>
        public static ProcessSettings Parse(string text) {
            var s = new ProcessSettings();
            if (string.IsNullOrWhiteSpace(text)) return s;
            var inv = CultureInfo.InvariantCulture;
            foreach (var part in text.Split(';')) {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                string k = part.Substring(0, eq).Trim(), v = part.Substring(eq + 1).Trim();
                double[] Arr() {
                    var a = v.Split(',').Select(x => double.TryParse(x, NumberStyles.Float, inv, out double d) ? d : double.NaN).ToArray();
                    return a.Length == Wavelets.Layers && a.All(d => !double.IsNaN(d)) ? a : null;
                }
                double Num(double fallback) => double.TryParse(v, NumberStyles.Float, inv, out double d) ? d : fallback;
                switch (k) {
                    case "g": s.Gains = Arr() ?? s.Gains; break;
                    case "d": s.Denoise = Arr() ?? s.Denoise; break;
                    case "lum": s.LuminanceOnly = v != "0"; break;
                    case "chroma": s.ChromaBlur = Num(s.ChromaBlur); break;
                    case "sat": s.Saturation = Num(s.Saturation); break;
                    case "gamma": s.Gamma = Num(s.Gamma); break;
                    case "dc": s.Deconv = v == "1"; break;
                    case "dfw": s.DeconvFwhm = Num(s.DeconvFwhm); break;
                    case "dit": s.DeconvIterations = (int)Math.Round(Num(s.DeconvIterations)); break;
                    case "dfd": s.DeconvFocalRatio = Num(s.DeconvFocalRatio); break;
                    case "dpx": s.DeconvPixelUm = Num(s.DeconvPixelUm); break;
                    case "dob": s.DeconvObstruction = Num(s.DeconvObstruction); break;
                    case "dpre": s.DeconvPreDenoise = Num(s.DeconvPreDenoise); break;
                    case "wn": s.Wiener = v == "1"; break;
                    case "wfw": s.WienerFwhm = Num(s.WienerFwhm); break;
                    case "wfo": s.WienerForce = Num(s.WienerForce); break;
                    case "fl": s.FinishLimb = Num(s.FinishLimb); break;
                    case "fc": s.FinishLocal = Num(s.FinishLocal); break;
                    case "fcr": s.FinishLocalRadius = Num(s.FinishLocalRadius); break;
                    case "fcl": s.FinishLocalLimit = Num(s.FinishLocalLimit); break;
                    case "fh": s.FinishHdr = Num(s.FinishHdr); break;
                    case "fhl": s.FinishHdrLayers = (int)Math.Round(Num(s.FinishHdrLayers)); break;
                    case "fm": s.FinishMoons = Num(s.FinishMoons); break;
                }
            }
            return s;
        }
    }

    /// <summary>Première étape du traitement, gardée d'un calcul à l'autre (jalon T2).</summary>
    internal sealed class ProcessCache {
        internal FloatImage Image;
        internal string Key;
        internal float[] R, G, B, Lum, LumDeconv;
    }

    /// <summary>
    /// Chaîne de traitement : couleurs recalées, balance, ondelettes (renforcement et bruit), bruit coloré, saturation,
    /// puis niveaux. La partie lourde (<see cref="ApplyCore"/>) est séparée des niveaux, très rapides, pour que les curseurs
    /// de niveaux répondent tout de suite.
    /// </summary>
    internal static class ProcessEngine {

        /// <summary>
        /// Traitement sans les niveaux ; valeurs non bornées. Jalon T2 : la première étape (couleurs recalées, balance,
        /// déconvolution, la plus lente) est gardée dans <paramref name="cache"/> : les ondelettes, le bruit coloré et la
        /// saturation se recalculent alors sans refaire la déconvolution.
        /// </summary>
        public static float[] ApplyCore(FloatImage img, ProcessSettings s, out double noise, ProcessCache cache = null, CancellationToken ct = default) {
            int w = img.Width, h = img.Height, n = w * h;
            noise = 0;
            var stage = FirstStage(img, s, cache, ct);

            // 3. ondelettes (sur la luminance déconvoluée s'il y a lieu)
            var baseLum = stage.LumDeconv ?? stage.Lum;
            if (img.Planes == 1) return Wavelets.Process(baseLum, w, h, s.Gains, s.Denoise, out noise);

            var r = (float[])stage.R.Clone();
            var g = (float[])stage.G.Clone();
            var b = (float[])stage.B.Clone();
            if (stage.LumDeconv != null) {
                for (int i = 0; i < n; i++) { float dl = stage.LumDeconv[i] - stage.Lum[i]; r[i] += dl; g[i] += dl; b[i] += dl; }
            }
            if (s.LuminanceOnly) {
                var l2 = Wavelets.Process(baseLum, w, h, s.Gains, s.Denoise, out noise);
                for (int i = 0; i < n; i++) { float dl = l2[i] - baseLum[i]; r[i] += dl; g[i] += dl; b[i] += dl; }
            } else {
                var planes = new[] { r, g, b };
                var noises = new double[3];
                Parallel.For(0, 3, c => { planes[c] = Wavelets.Process(planes[c], w, h, s.Gains, s.Denoise, out noises[c]); });
                r = planes[0]; g = planes[1]; b = planes[2];
                noise = noises[1];
            }

            return ChromaAndSaturation(r, g, b, w, h, s);
        }

        /// <summary>
        /// 1.7.1 : même chaîne que <see cref="ApplyCore"/> sans la déconvolution ni le renforcement des ondelettes (couleurs
        /// recalées, balance, réduction du bruit des ondelettes sur la luminance, bruit coloré, saturation) : l'aspect naturel
        /// des satellites, rendu hors de la planète par les finitions, avec un fond aussi propre. Réutilise la première étape
        /// de <paramref name="cache"/>.
        /// </summary>
        public static float[] ApplySoft(FloatImage img, ProcessSettings s, ProcessCache cache = null, CancellationToken ct = default) {
            int w = img.Width, h = img.Height, n = w * h;
            var stage = FirstStage(img, s, cache, ct);
            var l2 = Wavelets.Process(stage.Lum, w, h, new double[Wavelets.Layers], s.Denoise, out _);
            if (img.Planes == 1) return l2;
            var r = (float[])stage.R.Clone();
            var g = (float[])stage.G.Clone();
            var b = (float[])stage.B.Clone();
            for (int i = 0; i < n; i++) { float dl = l2[i] - stage.Lum[i]; r[i] += dl; g[i] += dl; b[i] += dl; }
            return ChromaAndSaturation(r, g, b, w, h, s);
        }

        /// <summary>4. bruit coloré : écarts à la luminance floutés ; 5. saturation ; plans entrelacés en sortie.</summary>
        private static float[] ChromaAndSaturation(float[] r, float[] g, float[] b, int w, int h, ProcessSettings s) {
            int n = w * h;
            bool chroma = s.ChromaBlur >= 0.3;
            float sat = (float)s.Saturation;
            if (chroma || Math.Abs(sat - 1) > 1e-3) {
                var lum = new float[n];
                var cr = new float[n]; var cg = new float[n]; var cb = new float[n];
                for (int i = 0; i < n; i++) {
                    float l = (r[i] + g[i] + b[i]) * (1f / 3f);
                    lum[i] = l; cr[i] = r[i] - l; cg[i] = g[i] - l; cb[i] = b[i] - l;
                }
                if (chroma) {
                    var chans = new[] { cr, cg, cb };
                    Parallel.For(0, 3, c => {
                        var o = new float[n];
                        var t = new float[n];
                        ImageMath.Gaussian(chans[c], o, t, w, h, s.ChromaBlur);
                        chans[c] = o;
                    });
                    cr = chans[0]; cg = chans[1]; cb = chans[2];
                }
                for (int i = 0; i < n; i++) {
                    r[i] = lum[i] + sat * cr[i];
                    g[i] = lum[i] + sat * cg[i];
                    b[i] = lum[i] + sat * cb[i];
                }
            }

            var result = new float[n * 3];
            for (int i = 0, o = 0; i < n; i++, o += 3) { result[o] = r[i]; result[o + 1] = g[i]; result[o + 2] = b[i]; }
            return result;
        }

        /// <summary>Clé de la première étape : ce qui la change.</summary>
        private static string StageKey(ProcessSettings s) {
            var inv = CultureInfo.InvariantCulture;
            string k = string.Format(inv, "{0:R}|{1:R}|{2:R}|{3:R}|{4:R}|{5:R}", s.ShiftRx, s.ShiftRy, s.ShiftBx, s.ShiftBy, s.GainR, s.GainB);
            if (s.Deconv)
                k += string.Format(inv, "|D{0:R}|{1}|{2:R}|{3:R}|{4:R}|{5:R}", s.DeconvFwhm, s.DeconvIterations, s.DeconvFocalRatio,
                                   s.DeconvPixelUm, s.DeconvObstruction, s.DeconvPreDenoise);
            if (s.Wiener)
                k += string.Format(inv, "|W{0:R}|{1:R}|{2:R}|{3:R}|{4:R}", s.WienerFwhm, s.WienerForce, s.DeconvFocalRatio,
                                   s.DeconvPixelUm, s.DeconvObstruction);
            return k;
        }

        /// <summary>1. rouge et bleu recalés sur le vert ; 2. balance ; luminance ; déconvolution de la luminance.</summary>
        private static ProcessCache FirstStage(FloatImage img, ProcessSettings s, ProcessCache cache, CancellationToken ct) {
            string key = StageKey(s);
            if (cache != null && ReferenceEquals(cache.Image, img) && cache.Key == key) return cache;
            int w = img.Width, h = img.Height, n = w * h;
            var st = cache ?? new ProcessCache();
            st.Image = null;
            if (img.Planes == 1) {
                st.R = st.G = st.B = null;
                st.Lum = img.Data;
            } else {
                var r = new float[n]; var g = new float[n]; var b = new float[n];
                var d = img.Data;
                for (int i = 0, o = 0; i < n; i++, o += 3) { r[i] = d[o]; g[i] = d[o + 1]; b[i] = d[o + 2]; }
                if (Math.Abs(s.ShiftRx) > 1e-3 || Math.Abs(s.ShiftRy) > 1e-3) r = ImageMath.Shifted(r, w, h, s.ShiftRx, s.ShiftRy, 0);
                if (Math.Abs(s.ShiftBx) > 1e-3 || Math.Abs(s.ShiftBy) > 1e-3) b = ImageMath.Shifted(b, w, h, s.ShiftBx, s.ShiftBy, 0);
                float gr = (float)s.GainR, gb = (float)s.GainB;
                var lum = new float[n];
                for (int i = 0; i < n; i++) { r[i] *= gr; b[i] *= gb; lum[i] = (r[i] + g[i] + b[i]) * (1f / 3f); }
                st.R = r; st.G = g; st.B = b; st.Lum = lum;
            }
            st.LumDeconv = null;
            if (s.Deconv && s.DeconvIterations > 0) {
                double k = s.DeconvPreDenoise;
                var pre = Wavelets.Process(st.Lum, w, h, new double[Wavelets.Layers], new[] { k, k * 2 / 3, k / 3, k / 6, 0, 0 }, out _);
                var psf = Deconvolution.Psf(s.DeconvFocalRatio, s.DeconvPixelUm, s.DeconvObstruction, s.DeconvFwhm, out int size);
                st.LumDeconv = Deconvolution.RichardsonLucy(pre, w, h, psf, size, s.DeconvIterations, ct);
            }
            if (s.Wiener) {
                // 1.9.0 : Wiener sur la luminance (déconvoluée par Richardson-Lucy s'il y a lieu)
                var psf = Deconvolution.Psf(s.DeconvFocalRatio, s.DeconvPixelUm, s.DeconvObstruction, s.WienerFwhm, out int size);
                st.LumDeconv = Deconvolution.Wiener(st.LumDeconv ?? st.Lum, w, h, psf, size, Math.Pow(10, -(1 + s.WienerForce)), ct);
            }
            st.Key = key;
            st.Image = img;
            return st;
        }

        /// <summary>Niveaux : noir, blanc et gamma ; résultat de 0 à 1.</summary>
        public static float[] Levels(float[] core, ProcessSettings s) {
            var o = new float[core.Length];
            float black = (float)s.Black, range = (float)Math.Max(1e-4, s.White - s.Black);
            double gamma = Math.Max(0.1, s.Gamma);
            bool linear = Math.Abs(gamma - 1) < 1e-3;
            float inv = (float)(1 / gamma);
            for (int i = 0; i < core.Length; i++) {
                float t = (core[i] - black) / range;
                t = t <= 0 ? 0 : (t >= 1 ? 1 : t);
                o[i] = linear ? t : (float)Math.Pow(t, inv);
            }
            return o;
        }

        /// <summary>Niveaux automatiques : noir au fond (0,5 % des pixels) ; les 0,05 % les plus clairs à 94 % (1.6.1), sur l'image finie.</summary>
        public static void AutoLevels(float[] core, int pixels, int planes, out double black, out double white) {
            float b = float.MaxValue, wv = 0;
            for (int c = 0; c < planes; c++) {
                b = Math.Min(b, ImageMath.Percentile(core, pixels, 0.5, 200000, planes, c));
                wv = Math.Max(wv, ImageMath.Percentile(core, pixels, 99.95, 200000, planes, c));
            }
            black = Math.Max(0, b);
            // 1.6.1 : les 0,05 % les plus clairs sont posés à 94 % et non à 100 % ; avec les finitions (disque plus uniforme),
            // le blanc tout en haut donnait une planète trop claire et 0,7 % du disque écrêté (remarque de Fred, 26/11/2026)
            white = Math.Max(black + 0.01, black + (wv - black) / AutoWhiteHeadroom);
        }

        /// <summary>Place des pixels les plus clairs après « Niveaux automatiques » (1.6.1).</summary>
        public const double AutoWhiteHeadroom = 0.94;

        /// <summary>Balance automatique : moyennes du rouge et du bleu ramenées à celle du vert, sur l'objet.</summary>
        public static void AutoBalance(FloatImage img, out double gainR, out double gainB) {
            gainR = gainB = 1;
            if (img.Planes != 3) return;
            int n = img.Width * img.Height;
            var d = img.Data;
            var lum = new float[n];
            for (int i = 0, o = 0; i < n; i++, o += 3) lum[i] = (d[o] + d[o + 1] + d[o + 2]) * (1f / 3f);
            float thr = 0.3f * ImageMath.Percentile(lum, n, 99.9);
            double r = 0, g = 0, b = 0;
            for (int i = 0, o = 0; i < n; i++, o += 3) {
                if (lum[i] <= thr) continue;
                r += d[o]; g += d[o + 1]; b += d[o + 2];
            }
            if (r <= 0 || g <= 0 || b <= 0) return;
            gainR = Math.Max(0.25, Math.Min(4, g / r));
            gainB = Math.Max(0.25, Math.Min(4, g / b));
        }

        /// <summary>
        /// Décalages du rouge et du bleu par rapport au vert (dispersion atmosphérique) : corrélation sur la zone de l'objet,
        /// à ± 8 px, sommet de parabole pour le sous-pixel. Renvoie le décalage à appliquer à chaque couleur.
        /// </summary>
        public static void AutoAlign(FloatImage img, out double rx, out double ry, out double bx, out double by) {
            rx = ry = bx = by = 0;
            if (img.Planes != 3) return;
            int w = img.Width, h = img.Height, n = w * h;
            var r = new float[n]; var g = new float[n]; var b = new float[n];
            var d = img.Data;
            for (int i = 0, o = 0; i < n; i++, o += 3) { r[i] = d[o]; g[i] = d[o + 1]; b[i] = d[o + 2]; }
            var tmp = new float[n];
            float[] Blur(float[] a) { var o = new float[n]; ImageMath.Gaussian(a, o, tmp, w, h, 1.2); return o; }
            var gb = Blur(g);

            // zone : cadre de l'objet (seuil à 25 % du maximum) réduit de 10 px pour rester dans l'image une fois décalé
            float thr = 0.25f * ImageMath.Percentile(gb, n, 99.9);
            int x0 = w, y0 = h, x1 = -1, y1 = -1;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    if (gb[y * w + x] > thr) { if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y; }
            const int margin = 10;
            x0 = Math.Max(margin, x0 - 8); y0 = Math.Max(margin, y0 - 8);
            x1 = Math.Min(w - 1 - margin, x1 + 8); y1 = Math.Min(h - 1 - margin, y1 + 8);
            if (x1 - x0 < 24 || y1 - y0 < 24) return;
            if (x1 - x0 > 600) { int c = (x0 + x1) / 2; x0 = c - 300; x1 = c + 300; }
            if (y1 - y0 > 600) { int c = (y0 + y1) / 2; y0 = c - 300; y1 = c + 300; }
            var zone = new IntRect(x0, y0, x1 - x0, y1 - y0);
            var t = new ImageMath.Template(gb, w, zone);

            (double X, double Y) Offset(float[] chan) {
                var cb = Blur(chan);
                var s = ImageMath.Search(t, cb, w, h, 0, 0, 8);
                if (s.Score < 0.5) return (0, 0);
                double ox = ImageMath.Parabola(ImageMath.Ncc(t, cb, w, h, s.Dx - 1, s.Dy), s.Score, ImageMath.Ncc(t, cb, w, h, s.Dx + 1, s.Dy));
                double oy = ImageMath.Parabola(ImageMath.Ncc(t, cb, w, h, s.Dx, s.Dy - 1), s.Score, ImageMath.Ncc(t, cb, w, h, s.Dx, s.Dy + 1));
                return (s.Dx + ox, s.Dy + oy);
            }
            // chan(p + D) ≈ vert(p) : on décale la couleur de D (même règle que l'empilement)
            var offR = Offset(r);
            var offB = Offset(b);
            rx = offR.X; ry = offR.Y; bx = offB.X; by = offB.Y;
        }
    }
}
