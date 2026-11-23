using NINA.Core.Utility;
using System;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

namespace Pianeta.Core {

    /// <summary>
    /// Accès par réflexion aux membres de la caméra que l'on n'est pas certain de trouver sous ce nom dans toutes les versions de NINA
    /// (zone de capteur, binning, mode vidéo…). Une absence ne provoque pas d'erreur de compilation : la fonction est simplement indisponible.
    /// Les interfaces sont examinées avant la classe, pour trouver aussi les membres implémentés explicitement.
    /// </summary>
    internal static class Reflect {

        private const BindingFlags Pub = BindingFlags.Instance | BindingFlags.Public;

        private static PropertyInfo FindProperty(object o, string name) {
            if (o == null) return null;
            var type = o.GetType();
            foreach (var itf in type.GetInterfaces()) {
                var p = itf.GetProperty(name, Pub);
                if (p != null) return p;
            }
            try { return type.GetProperty(name, Pub); } catch (AmbiguousMatchException) { return type.GetProperties(Pub).FirstOrDefault(x => x.Name == name); }
        }

        private static MethodInfo FindMethod(object o, string name, int parameterCount) {
            if (o == null) return null;
            var type = o.GetType();
            foreach (var itf in type.GetInterfaces()) {
                var m = itf.GetMethods(Pub).FirstOrDefault(x => x.Name == name && x.GetParameters().Length == parameterCount);
                if (m != null) return m;
            }
            return type.GetMethods(Pub).FirstOrDefault(x => x.Name == name && x.GetParameters().Length == parameterCount);
        }

        public static bool Has(object o, string name) => FindProperty(o, name) != null;

        public static object Get(object o, string name) {
            try { return FindProperty(o, name)?.GetValue(o); } catch (Exception) { return null; }
        }

        /// <summary>Lit un chemin de propriétés séparées par des points, par exemple « Camera.Name ».</summary>
        public static object GetPath(object o, string path) {
            foreach (var part in path.Split('.')) {
                if (o == null) return null;
                o = Get(o, part);
            }
            return o;
        }

        public static bool Set(object o, string name, object value) {
            try {
                var p = FindProperty(o, name);
                if (p == null || !p.CanWrite) return false;
                p.SetValue(o, ConvertTo(value, p.PropertyType));
                return true;
            } catch (Exception ex) {
                Logger.Debug($"Pianeta : {name} = {value} refusé ({ex.InnerException?.Message ?? ex.Message})");
                return false;
            }
        }

        public static bool HasMethod(object o, string name, int parameterCount) => FindMethod(o, name, parameterCount) != null;

        /// <summary>Appelle une méthode ; les arguments sont convertis vers les types attendus (short pour SetBinning, etc.).</summary>
        public static object Call(object o, string name, params object[] args) {
            var m = FindMethod(o, name, args.Length) ?? throw new MissingMethodException(o?.GetType().Name, name);
            var ps = m.GetParameters();
            var converted = new object[args.Length];
            for (int i = 0; i < args.Length; i++) converted[i] = ConvertTo(args[i], ps[i].ParameterType);
            try {
                return m.Invoke(o, converted);
            } catch (TargetInvocationException ex) when (ex.InnerException != null) {
                throw ex.InnerException;
            }
        }

        /// <summary>Appelle une méthode asynchrone et renvoie le résultat de sa tâche (null pour une tâche sans résultat).</summary>
        public static async Task<object> CallAsync(object o, string name, params object[] args) {
            var r = Call(o, name, args);
            if (r is Task t) {
                await t.ConfigureAwait(false);
                var resultProperty = t.GetType().GetProperty("Result");
                if (resultProperty == null) return null;
                var value = resultProperty.GetValue(t);
                return value?.GetType().Name == "VoidTaskResult" ? null : value;
            }
            return r;
        }

        public static double Num(object v, double fallback) {
            try { return v == null ? fallback : Convert.ToDouble(v, CultureInfo.InvariantCulture); } catch (Exception) { return fallback; }
        }

        public static bool Bool(object v) => v is bool b && b;

        private static object ConvertTo(object value, Type target) {
            if (value == null) return null;
            var t = Nullable.GetUnderlyingType(target) ?? target;
            if (t.IsInstanceOfType(value)) return value;
            if (t.IsEnum) return Enum.ToObject(t, value);
            return Convert.ChangeType(value, t, CultureInfo.InvariantCulture);
        }
    }
}
