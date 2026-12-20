// Loader for the Wagnard-style XML offset table (MIT format). Shape
// (verified against the real community file, EdMOZA_Offsets.xml):
//   <pointers>
//     <Horizons>
//       <Speed  Offsets="5"  Offset_0="04206C48" Offset_1="8" ... />
//       <SRV_Roll Offsets="7" Offset_0="..." ... Offset_6="400" />
//     </Horizons>
//     <Odyssey> ... </Odyssey>
//   </pointers>
// The element tag is the field name; "Offsets" is the decimal chain length; each
// "Offset_N" is a hex value (spaces around '=' are tolerated). A missing or
// malformed chain yields an empty (all-zero) field rather than a throw.

using System;
using System.Collections.Generic;
using System.Xml.Linq;

namespace EdMoza.Memory.Offsets;

public static class WagnardXmlOffsets
{
    /// <summary>
    /// The DOCUMENTED version-tag scheme for non-bundled offset docs (W13-DEV,
    /// t_6bd03ec5): the ED game build a doc was measured on rides as the root element's
    /// <c>version</c> attribute, e.g. <c>&lt;pointers version="4.5.0.2"&gt;</c>. Reads that
    /// attribute, or null when the doc is unparseable or the attribute is absent (the
    /// bundled file, whose tag lives in the catalog sidecar, is one such doc).
    /// </summary>
    public static string? ReadVersionAttribute(string xml)
    {
        try
        {
            var doc = XDocument.Parse(xml);
            return doc.Root?.Attribute("version")?.Value;
        }
        catch (Exception) { return null; }   // malformed → no tag → not a match
    }

    /// <summary>Stamp (or rewrite) the root <c>version</c> attribute so a cached doc is
    /// self-describing and selectable by the data-dir scan when copied out of the cache.
    /// Returns the input unchanged when the doc cannot be parsed (never throws).</summary>
    public static string WithVersionAttribute(string xml, string version)
    {
        try
        {
            var doc = XDocument.Parse(xml);
            if (doc.Root != null) doc.Root.SetAttributeValue("version", version);
            return doc.ToString(SaveOptions.DisableFormatting);
        }
        catch (Exception) { return xml; }
    }

    /// <summary>Parse an EdMOZA_Offsets.xml document into one table per section
    /// (e.g. "Horizons", "Odyssey").</summary>
    public static List<OffsetTable> Load(string xml, string gameVersion, string source)
    {
        var result = new List<OffsetTable>();
        var doc = XDocument.Parse(xml);
        if (doc.Root == null) return result;

        foreach (var section in doc.Root.Elements())
        {
            var fields = new List<OffsetField>();
            foreach (var field in section.Elements())
            {
                var count = ParseCount(field.Attribute("Offsets"));
                var offs = new long[count];
                for (var i = 0; i < count; i++)
                {
                    var attr = field.Attribute("Offset_" + i);
                    offs[i] = attr != null ? Hex.Parse(attr.Value) : 0L;
                }
                fields.Add(new OffsetField(field.Name.LocalName, offs));
            }
            result.Add(new OffsetTable(source, gameVersion, section.Name.LocalName, fields));
        }
        return result;
    }

    private static int ParseCount(XAttribute? attr)
    {
        if (attr == null || attr.Value == null || attr.Value.Trim().Length == 0) return 0;
        var s = attr.Value.Trim();
        var n = 0;
        foreach (var c in s)
        {
            if (c < '0' || c > '9') return 0;
            n = (n * 10) + (c - '0');
            if (n > 64) return 64;
        }
        return n;
    }
}