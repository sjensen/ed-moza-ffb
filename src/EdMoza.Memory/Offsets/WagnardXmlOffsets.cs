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