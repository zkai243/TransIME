namespace TransIme.Core.InputEngine;

/// <summary>
/// Built-in zero-dependency Pinyin phrase engine for Phase 1 input pipeline verification.
/// Allows typing real Chinese sentences immediately without external Rime data files,
/// while sharing the exact IChineseInputEngine contract as RimeNativeInputEngine.
/// </summary>
public sealed class BuiltinPinyinEngine : IChineseInputEngine
{
    private static readonly Dictionary<string, string[]> Lexicon = new(StringComparer.OrdinalIgnoreCase)
    {
        // Common phrases & test sentences
        ["nihao"] = ["你好", "拟好"],
        ["shijie"] = ["世界", "视界"],
        ["jintian"] = ["今天", "津贴"],
        ["mingtian"] = ["明天"],
        ["zuotian"] = ["昨天"],
        ["tianqi"] = ["天气", "田七"],
        ["henhao"] = ["很好"],
        ["bucuo"] = ["不错"],
        ["xiexie"] = ["谢谢"],
        ["duibuqi"] = ["对不起"],
        ["meiguanxi"] = ["没关系"],
        ["women"] = ["我们"],
        ["nimen"] = ["你们"],
        ["tamen"] = ["他们", "她们"],
        ["xianzai"] = ["现在"],
        ["kaishi"] = ["开始"],
        ["ceshi"] = ["测试"],
        ["fanyi"] = ["翻译"],
        ["shurufa"] = ["输入法"],
        ["zhongwen"] = ["中文"],
        ["yingwen"] = ["英文"],
        ["xiangmu"] = ["项目"],
        ["jishuyanzheng"] = ["技术验证"],
        ["yuanxing"] = ["原型"],
        ["chenggong"] = ["成功"],
        ["shibai"] = ["失败"],
        ["quxiao"] = ["取消"],
        ["queren"] = ["确认"],
        ["shangping"] = ["上屏"],
        ["yulan"] = ["预览"],
        ["chuangkou"] = ["窗口"],
        ["qiehuan"] = ["切换"],
        ["wenti"] = ["问题"],
        ["fangan"] = ["方案"],
        ["kaifa"] = ["开发"],
        ["gongzuo"] = ["工作"],
        ["xuexi"] = ["学习"],
        ["shijian"] = ["时间"],
        ["huiyi"] = ["会议"],
        ["youjian"] = ["邮件"],
        ["fasong"] = ["发送"],
        ["qingwen"] = ["请问"],
        ["keyi"] = ["可以"],
        ["xuyao"] = ["需要"],
        ["bangzhu"] = ["帮助"],
        ["zhichi"] = ["支持"],
        ["diannao"] = ["电脑"],
        ["ruanjian"] = ["软件"],
        ["xitong"] = ["系统"],
        ["wangluo"] = ["网络"],
        ["shuju"] = ["数据"],
        ["anquan"] = ["安全"],
        ["kuaijiejian"] = ["快捷键"],

        // Single syllables
        ["wo"] = ["我", "握", "窝"],
        ["ni"] = ["你", "拟", "泥"],
        ["ta"] = ["他", "她", "它"],
        ["de"] = ["的", "得", "地"],
        ["le"] = ["了", "乐"],
        ["shi"] = ["是", "时", "事", "试"],
        ["bu"] = ["不", "步", "部"],
        ["zai"] = ["在", "再", "载"],
        ["you"] = ["有", "又", "右"],
        ["he"] = ["和", "合", "河"],
        ["zhe"] = ["这", "着"],
        ["ge"] = ["个", "各", "歌"],
        ["yi"] = ["一", "以", "已", "意"],
        ["er"] = ["二", "而", "儿"],
        ["san"] = ["三", "散"],
        ["si"] = ["四", "思", "私"],
        ["wu"] = ["五", "无", "物"],
        ["hen"] = ["很", "狠"],
        ["hao"] = ["好", "号", "耗"],
        ["ma"] = ["吗", "妈", "马"],
        ["ne"] = ["呢"],
        ["ba"] = ["吧", "把", "八"],
        ["ya"] = ["呀", "压"],
        ["yao"] = ["要", "药", "邀"],
        ["xiang"] = ["想", "向", "项", "像"],
        ["qu"] = ["去", "区", "取"],
        ["lai"] = ["来", "赖"],
        ["kan"] = ["看", "砍"],
        ["shuo"] = ["说", "硕"],
        ["zuo"] = ["做", "作", "坐"],
        ["yong"] = ["用", "永"],
        ["neng"] = ["能"],
        ["hui"] = ["会", "回", "汇"],
        ["dao"] = ["到", "道", "导"],
        ["gei"] = ["给"],
        ["qing"] = ["请", "清", "轻"],
        ["wen"] = ["问", "文", "稳"],
        ["da"] = ["大", "打", "答"],
        ["xiao"] = ["小", "效", "笑"],
        ["duo"] = ["多", "夺"],
        ["shao"] = ["少", "烧"],
        ["xin"] = ["新", "心", "信"],
        ["jiu"] = ["就", "旧", "九"],
        ["dou"] = ["都", "豆"],
        ["ye"] = ["也", "页", "业"],
        ["hai"] = ["还", "海"],
        ["zhen"] = ["真", "针"],
        ["kuai"] = ["快", "块"],
        ["man"] = ["慢", "满"],
        ["dui"] = ["对", "队"],
        ["cuo"] = ["错", "措"],
        ["zhong"] = ["中", "重", "种"],
        ["ying"] = ["英", "应", "影"],
        ["ju"] = ["句", "具", "局"],
        ["ci"] = ["词", "次", "此"],
        ["zi"] = ["字", "自", "资"],
        ["fa"] = ["发", "法"],
        ["ji"] = ["记", "机", "极", "及"],
        ["ben"] = ["本", "奔"],
        ["ce"] = ["测", "策"],
        ["yan"] = ["验", "研", "言"],
        ["zheng"] = ["正", "证", "整"],
    };

    private string _pinyin = string.Empty;
    private List<CandidateItem> _candidates = [];

    public string EngineName => "BuiltinPinyin (Phase 1 Prototype)";
    public string PinyinBuffer => _pinyin;
    public IReadOnlyList<CandidateItem> Candidates => _candidates;

    public bool FeedAsciiLetter(char c)
    {
        if (!char.IsAsciiLetter(c))
        {
            return false;
        }

        _pinyin += char.ToLowerInvariant(c);
        RebuildCandidates();
        return true;
    }

    public bool Backspace()
    {
        if (_pinyin.Length == 0)
        {
            return false;
        }

        _pinyin = _pinyin[..^1];
        RebuildCandidates();
        return true;
    }

    public bool PageNext() => false;
    public bool PagePrev() => false;

    public string? SelectCandidate(int index)
    {
        if (index < 0 || index >= _candidates.Count)
        {
            return null;
        }

        var item = _candidates[index];
        _pinyin = item.ConsumedPinyinLength >= _pinyin.Length
            ? string.Empty
            : _pinyin[item.ConsumedPinyinLength..];
        RebuildCandidates();
        return item.Text;
    }

    public void Clear()
    {
        _pinyin = string.Empty;
        _candidates.Clear();
    }

    private void RebuildCandidates()
    {
        _candidates = [];
        if (string.IsNullOrEmpty(_pinyin))
        {
            return;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);

        // 1. Longest-prefix match (phrases first, then single syllables)
        for (int len = _pinyin.Length; len >= 1; len--)
        {
            string prefix = _pinyin[..len];
            if (Lexicon.TryGetValue(prefix, out var words))
            {
                foreach (var w in words)
                {
                    if (seen.Add(w))
                    {
                        _candidates.Add(new CandidateItem(w, len));
                    }
                }
            }
        }

        // 2. Prefix completion suggestions when typing partial pinyin
        if (_candidates.Count < 5)
        {
            foreach (var kv in Lexicon)
            {
                if (kv.Key.Length > _pinyin.Length && kv.Key.StartsWith(_pinyin, StringComparison.OrdinalIgnoreCase))
                {
                    var w = kv.Value[0];
                    if (seen.Add(w))
                    {
                        _candidates.Add(new CandidateItem(w, _pinyin.Length));
                        if (_candidates.Count >= 5) break;
                    }
                }
            }
        }

        // 3. Always allow raw ASCII fallback as the last candidate
        if (seen.Add(_pinyin))
        {
            _candidates.Add(new CandidateItem(_pinyin, _pinyin.Length));
        }

        if (_candidates.Count > 5)
        {
            _candidates = _candidates.Take(5).ToList();
        }
    }

    public void Dispose()
    {
    }
}
