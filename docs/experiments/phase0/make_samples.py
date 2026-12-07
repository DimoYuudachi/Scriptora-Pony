"""Build synthetic fixtures and their manually specified answer key."""
import json
from pathlib import Path

from openpyxl import Workbook, load_workbook
from openpyxl.styles import Border, Side

root = Path(__file__).resolve().parent / "samples"
root.mkdir(exist_ok=True)
cases = [
    ("ojt", "OJT_261207", "OJT_261130",
     {"A1":"区分","B1":"項目","C1":"目標","D1":"習得度","E1":"やれるようになったこと","F1":"課題",
      "A2":"開発","B2":"検証","C2":"結果を記録する"},
     [("D2","開発・検証／習得度","Percentage",0.6),
      ("E2","開発・検証／やれるようになったこと","Text","架空案件ゼブラで端末17台を復旧した"),
      ("F2","開発・検証／課題","Text","確認手順に支援が必要だった")]),
    ("daily", "本日", "前日",
     {"A1":"業務日報","A2":"作業","B2":"時間","C2":"状態","B5":"=SUM(B3:B4)","A5":"合計"},
     [(f"{col}{row}",f"{label}{row-2}",kind,value) for row in (3,4)
      for col,label,kind,value in [("A","作業","Text","資料確認"),("B","時間","Number",2),("C","状態","Text","完了")]]),
    ("goals", "当期", "前期",
     {"A1":"目標管理表","A2":"目標","A3":"達成基準","A4":"振り返り"},
     [("B2:C2","目標","Text","確認手順を整理する"),("B3:C3","達成基準","Text","手順を三件確認"),("B4:C5","振り返り","Text","三件確認した")]),
    ("test", "今回", "前回",
     {"A1":"試験結果","A3":"TC-01","A5":"TC-02"},
     [("B3","TC-01結果","Text","合格"),("B5","TC-02結果","Text","不合格"),("C5","TC-02所見","Text","再試験が必要")]),
    ("expense", "申請", "前回申請",
     {"A1":"費用申請書","A2":"用途","A3":"数量","A4":"単価","A5":"合計","B5":"=B3*B4"},
     [("B2","用途","Text","試験用備品"),("B3","数量","Number",2),("B4","単価","Number",500)]),
]
key = []
for name, target, history, fixed, inputs in cases:
    book = Workbook()
    book.active.title = target
    book.create_sheet(history)
    for sheet in book:
        for cell, value in fixed.items():
            sheet[cell] = value
        for region, _, kind, value in inputs:
            if ":" in region:
                sheet.merge_cells(region)
            cell = sheet[region.split(":")[0]]
            cell.border = Border(bottom=Side(style="thin"))
            if kind == "Percentage":
                cell.number_format = "0%"
            if sheet.title == history:
                cell.value = value
        for column in "ABCDEF"[:sheet.max_column]:
            sheet.column_dimensions[column].width = 24
    path = root / f"{name}.xlsx"
    book.save(path)
    saved = load_workbook(path)
    assert saved.sheetnames == [target, history]
    for region, _, _, value in inputs:
        anchor = region.split(":")[0]
        assert saved[target][anchor].value is None and saved[history][anchor].value == value
        assert ":" not in region or region in saved[target].merged_cells
    for cell, value in fixed.items():
        assert saved[target][cell].value == value
    key.append(dict(file=path.name, target=target, history=history,
        regions=[dict(range=r, semanticName=n, dataType=t, writable=True, historyRange=r)
                 for r,n,t,_ in inputs] +
                [dict(range=r, semanticName=v if not v.startswith("=") else "合計",
                      dataType="Formula" if v.startswith("=") else "Text", writable=False)
                 for r,v in fixed.items()]))
(root.parent / "annotations.json").write_text(json.dumps(key, ensure_ascii=False, indent=2)+"\n", encoding="utf-8")
