# 在线曲库与下载条件

映和在应用内完成搜索、试听、下载管理和来源查看。首次下载到本机时选择保存目录。单曲、整张专辑、翻唱、改编和封面可能涉及不同权利。请逐首核对来源和许可。

## 曲库范围

[音乐坞 RuiC-MusicDock 的对应版本](https://github.com/HRuiCcc/RuiC-MusicDock/tree/c993ebc9f96d41f7ea6086946c2fd70e64575bc4)提供了开源下载工具逻辑。映和独立实现曲库查询、来源核对和播放。开发版已接入其默认音源中的五个，另有三个补充曲库。曲库名表示可搜索的内容范围，其中自由音乐档案与互联网档案馆共用服务主机。

| 曲库 | 范围 | 下载依据 |
| --- | --- | --- |
| [维基共享](https://commons.wikimedia.org/wiki/Commons:Reusing_content_outside_Wikimedia) | 音频文件，必要时通过 Openverse 找到条目编号 | 回查共享资源元数据、许可或公有领域标记、署名、限制、大小和 SHA-1 |
| [Audius](https://docs.audius.co/api/) | 可公开播放的录音 | 只为[创作者开放的下载](https://help.audius.co/product/editing-your-release)请求原文件。曲目声明允许下载、无需条件、访问许可、文件标识和文件格式需同时匹配。试听与原文件可有不同格式 |
| [ccMixter](https://ccmixter.org/) | 来源明确的混音与原创作品 | 仅选上传条目的首个主文件，确认公开下载地址、作品许可、大小和 SHA-1，避免将单独分轨当成整首 |
| [Jamendo](https://www.jamendo.com/) | Openverse 收录的 Jamendo 开放许可录音 | 核对作品编号、作者、CC 说明、索引详情和专用下载附件。索引更新可能滞后，详见下文 |
| [自由音乐档案](https://archive.org/details/freemusicarchive) | 互联网档案馆的 Free Music Archive 专区，未覆盖 [FMA 全站](https://freemusicarchive.org/app-developers) | 条目必须属于该集合，使用有许可和 MD5 的原始上传文件 |
| [互联网档案馆](https://archivesupport.zendesk.com/hc/en-us/articles/360014759692-Rights) | 补充曲库，独立筛选带许可的 FLAC | 条目和文件均通过访问限制检查，校验大小、MD5、实际格式和音轨 |
| [Incompetech](https://incompetech.com/agent-section/) | 补充曲库，Kevin MacLeod 公开目录 | 核对 ISRC、目录中的 MP3、时长和作者的 CC BY 4.0 声明 |
| [Scott Buckley](https://www.scottbuckley.com.au/library/using-this-music/) | 补充曲库，作者发布的配乐 | 作品的 CC BY 4.0 标记、明确下载的 MP3 以及同站附件的大小与时长需匹配 |

网易云音乐、酷我音乐和 5sing 暂未接入。映和未获得这三家的应用接入与曲库下载授权，也没有相应的签约服务配置。接入前需核对[网易云音乐服务条款](https://music.163.com/html/web2/service.html)、[酷我音乐服务协议](https://2496.kuwo.cn/regterm.html)、[5sing 用户协议](https://5sing.kugou.com/topic/help/permission.html)及具体授权范围。软件不把网站入口计为可用曲库。

## 下载与校验

- 应用内「来源与许可」显示标题、提供者、署名、许可和可用的作品地址。按「复制来源与署名」仅向系统剪贴板写入这些公开信息。试听与封面仅用会话内存。曲库只返回部分匹配项目，受限、缺少必要信息或格式不支持的记录会被过滤。
- [Openverse 的 Jamendo 导入器](https://github.com/WordPress/openverse/blob/3bfeb014b8f86294226c2b51b673919ad463aa82/catalog/dags/providers/provider_api_scripts/jamendo.py)会清理禁用下载的记录。Openverse 公开响应通常没有 [Jamendo 的逐曲下载开关](https://developer.jamendo.com/v3.0/tracks)。遇到明确禁用或异常标记，映和只保留试听。保存时重新读取索引详情，要求专用下载路径返回完整附件。该路径不会把试听流写入文件，索引复查仍不能证明作者此刻的开关状态。
- 开始保存前重新核对曲目来源、作者、许可、文件身份和格式。来源提供摘要时比对原值，其他曲目需有明确的响应长度和已知时长。网络头、文件签名、传输长度、libmpv 音轨探测与时长检查通过后才以不可覆盖的文件名发布。只保存原始格式，不补写标签，不把有损音频转为无损。
- 保存的来源记录对应下载当时的信息。资料库备份只包含记录，原文件需单独备份。重新扫描未变化的文件会保留来源，替换文件后清除旧署名。导入旧资料不会授权新的下载目录。
- 本功能主要整合开源项目实现。具体代码和许可见[第三方声明](../THIRD_PARTY_NOTICES.md)，音乐版权归相应权利人。下载权限不包含任意再分发、改编或商业使用许可。请求主机与触发条件见[联网行为](NETWORK.md)。
