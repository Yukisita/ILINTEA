# ILINTEA（イリンテア）
<img width="128" height="128" alt="ILINTEA_icon_128" src="https://github.com/user-attachments/assets/42065b4c-fc32-44f9-b01c-24554faa07a6" />

配信・収録で、スタッフから出演者へ原稿や進行の指示、残り時間をリアルタイムに伝えるブラウザー型プロンプターです。

名前は **Integrated Live Information Terminal Application** の略称です。

## 主な機能

- 原稿・テキスト・時計・画像を自由に配置
- テキスト・時計・アラームの文字サイズを枠に合わせて自動調整
- 複数端末でのリアルタイム編集・閲覧
- 編集用のPreviewと、出演者への表示を確認するProgram
- 原稿の自動スクロール、表示予約、残り時間のカウントダウン
- 画面の強調通知、左右・上下反転、全画面表示
- レイアウト・原稿・画像の保存と読み込み
- 日本語・英語の表示切り替え

## 利用について

1台のPCでILINTEAを起動し、同じLAN内の端末からブラウザーで利用します。スタッフは編集画面で内容を準備・操作し、出演者は共有された閲覧URLを開くだけで確認できます。編集・閲覧端末への専用アプリのインストールは不要です。

Windowsでは、`ILINTEA.exe` を起動するとタスクバーの通知領域に常駐し、サーバー起動後に既定のブラウザーで管理画面を自動的に開きます。アイコンを右クリックし、「Web管理画面を開く」を選ぶと管理画面を再度開けます。ブラウザーを閉じたあともサーバーは稼働し、「ILINTEAを終了」で停止できます。

自動起動を無効にする場合は、`ILINTEA.ini` の設定を次のように変更してください。

```ini
[Startup]
OpenEditor=False
```

起動するPCにはASP.NET Core 10のランタイムが必要です。Windows版では .NET Desktop Runtime 10 も必要です（.NET 10 SDKには両方が含まれます）。

## ライセンス

[MIT License](LICENSE) — Copyright (c) 2026 S.Yukisita

第三者のライセンス・著作権表示は[THIRD-PARTY-NOTICES.txt](licenses/THIRD-PARTY-NOTICES.txt)をご覧ください。
