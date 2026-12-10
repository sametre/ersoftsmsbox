using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace ERSoftSMSBox.Messaging;

internal sealed record ExcelReportSheet(string Name,string[] Headers,IEnumerable<object?[]> Rows);

internal static class ExcelReportWriter
{
    private const string Main="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Relations="http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    internal static void Write(string path,params ExcelReportSheet[] sheets)
    {
        if(sheets.Length==0)throw new ArgumentException("En az bir rapor sayfası gerekli.");
        using FileStream stream=File.Create(path);
        using ZipArchive zip=new(stream,ZipArchiveMode.Create);
        void Xml(string name,XElement root){using Stream target=zip.CreateEntry(name).Open();root.Save(target);}
        XNamespace content="http://schemas.openxmlformats.org/package/2006/content-types";
        XNamespace relation="http://schemas.openxmlformats.org/package/2006/relationships";
        XNamespace main=Main;
        Xml("[Content_Types].xml",new XElement(content+"Types",
            new XElement(content+"Default",new XAttribute("Extension","rels"),new XAttribute("ContentType","application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(content+"Default",new XAttribute("Extension","xml"),new XAttribute("ContentType","application/xml")),
            new XElement(content+"Override",new XAttribute("PartName","/xl/workbook.xml"),new XAttribute("ContentType","application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")),
            new XElement(content+"Override",new XAttribute("PartName","/xl/styles.xml"),new XAttribute("ContentType","application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml")),
            sheets.Select((_,i)=>new XElement(content+"Override",new XAttribute("PartName",$"/xl/worksheets/sheet{i+1}.xml"),new XAttribute("ContentType","application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")))));
        Xml("_rels/.rels",new XElement(relation+"Relationships",new XElement(relation+"Relationship",new XAttribute("Id","rId1"),new XAttribute("Type",Relations+"/officeDocument"),new XAttribute("Target","xl/workbook.xml"))));
        Xml("xl/workbook.xml",new XElement(main+"workbook",new XAttribute(XNamespace.Xmlns+"r",Relations),new XElement(main+"sheets",sheets.Select((sheet,i)=>new XElement(main+"sheet",new XAttribute("name",sheet.Name),new XAttribute("sheetId",i+1),new XAttribute(XName.Get("id",Relations),$"rId{i+1}"))))));
        Xml("xl/_rels/workbook.xml.rels",new XElement(relation+"Relationships",sheets.Select((_,i)=>new XElement(relation+"Relationship",new XAttribute("Id",$"rId{i+1}"),new XAttribute("Type",Relations+"/worksheet"),new XAttribute("Target",$"worksheets/sheet{i+1}.xml"))),
            new XElement(relation+"Relationship",new XAttribute("Id","styles"),new XAttribute("Type",Relations+"/styles"),new XAttribute("Target","styles.xml"))));
        Xml("xl/styles.xml",XElement.Parse("""
            <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
            <numFmts count="2"><numFmt numFmtId="164" formatCode="dd.mm.yyyy hh:mm:ss"/><numFmt numFmtId="165" formatCode="#,##0.00"/></numFmts>
            <fonts count="2"><font><sz val="11"/><name val="Calibri"/></font><font><b/><color rgb="FFFFFFFF"/><sz val="11"/><name val="Calibri"/></font></fonts>
            <fills count="3"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor rgb="FF17365D"/><bgColor indexed="64"/></patternFill></fill></fills>
            <borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders>
            <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
            <cellXfs count="4"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/><xf numFmtId="0" fontId="1" fillId="2" borderId="0" xfId="0" applyFont="1" applyFill="1"/><xf numFmtId="164" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/><xf numFmtId="165" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/></cellXfs>
            <cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>
            </styleSheet>
            """));
        for(int i=0;i<sheets.Length;i++)
        {
            ExcelReportSheet sheet=sheets[i];
            using Stream target=zip.CreateEntry($"xl/worksheets/sheet{i+1}.xml").Open();
            using XmlWriter writer=XmlWriter.Create(target,new XmlWriterSettings{Encoding=new System.Text.UTF8Encoding(false)});
            writer.WriteStartElement("worksheet",Main);
            writer.WriteStartElement("sheetViews",Main);writer.WriteStartElement("sheetView",Main);writer.WriteAttributeString("workbookViewId","0");
            writer.WriteStartElement("pane",Main);writer.WriteAttributeString("ySplit","1");writer.WriteAttributeString("topLeftCell","A2");writer.WriteAttributeString("activePane","bottomLeft");writer.WriteAttributeString("state","frozen");writer.WriteEndElement();writer.WriteEndElement();writer.WriteEndElement();
            writer.WriteStartElement("cols",Main);
            for(int column=0;column<sheet.Headers.Length;column++)
            {
                writer.WriteStartElement("col",Main);writer.WriteAttributeString("min",(column+1).ToString(CultureInfo.InvariantCulture));writer.WriteAttributeString("max",(column+1).ToString(CultureInfo.InvariantCulture));
                writer.WriteAttributeString("width",Math.Clamp(sheet.Headers[column].Length+6,18,60).ToString(CultureInfo.InvariantCulture));writer.WriteAttributeString("customWidth","1");writer.WriteEndElement();
            }
            writer.WriteEndElement();writer.WriteStartElement("sheetData",Main);
            int number=1;
            void Row(object?[] values,bool header)
            {
                writer.WriteStartElement("row",Main);writer.WriteAttributeString("r",number.ToString(CultureInfo.InvariantCulture));
                for(int column=0;column<values.Length;column++)
                {
                    object? value=values[column];writer.WriteStartElement("c",Main);writer.WriteAttributeString("r",ColumnName(column)+number.ToString(CultureInfo.InvariantCulture));
                    if(header)writer.WriteAttributeString("s","1");
                    if(value is DateTime date)
                    {writer.WriteAttributeString("s","2");writer.WriteElementString("v",Main,date.ToOADate().ToString("R",CultureInfo.InvariantCulture));}
                    else if(value is decimal or double or float or int or long or short)
                    {if(value is decimal or double or float)writer.WriteAttributeString("s","3");writer.WriteElementString("v",Main,Convert.ToString(value,CultureInfo.InvariantCulture));}
                    else
                    {
                        writer.WriteAttributeString("t","inlineStr");writer.WriteStartElement("is",Main);writer.WriteStartElement("t",Main);writer.WriteAttributeString("xml","space",null,"preserve");
                        string text=Convert.ToString(value,CultureInfo.GetCultureInfo("tr-TR"))??"";
                        writer.WriteString(new string(text.Where(c=>XmlConvert.IsXmlChar(c)||char.IsSurrogate(c)).ToArray()));writer.WriteEndElement();writer.WriteEndElement();
                    }
                    writer.WriteEndElement();
                }
                writer.WriteEndElement();number++;
            }
            Row(sheet.Headers.Cast<object?>().ToArray(),true);
            foreach(object?[] row in sheet.Rows)Row(row,false);
            writer.WriteEndElement();writer.WriteStartElement("autoFilter",Main);writer.WriteAttributeString("ref",$"A1:{ColumnName(sheet.Headers.Length-1)}{number-1}");writer.WriteEndElement();writer.WriteEndElement();
        }
    }

    private static string ColumnName(int index)
    {
        string name="";for(index++;index>0;index=(index-1)/26)name=(char)('A'+(index-1)%26)+name;return name;
    }
}
