"""Conseils de préparation d'examen dans le chat de WinAI (01/12/2026) : un élève qui demande comment préparer
son examen reçoit des conseils fondés sur SON examen, sa date, son plan du Coach d'examen et les annales WinPlus
de cet examen. Base simulée."""

from datetime import date, datetime, timezone
from types import SimpleNamespace

import pytest

import routes.chatbot_routes as cb
from auth import UserTokenData
from schemas import ChatbotContextRequest


def _user(user_id=7, role="student"):
    return UserTokenData(user_id=user_id, email="u@example.test", role=role)


# ── détection de la demande ─────────────────────────────────────────────────

@pytest.mark.parametrize("message", [
    "Comment préparer mon BAC ?",
    "J'ai le BEPC dans 3 mois, aide-moi à réviser",
    "Des conseils pour réussir mon examen ?",
    "Je stresse pour le concours de l'ENSP",
    "Fais-moi un plan de révision",
    "Comment réviser pour la composition de maths de vendredi ?",
    "How should I prepare for the GCE O level?",
    "Je vais passer le probatoire, je commence par quoi ?",
])
def test_demandes_de_preparation_reconnues(message):
    assert cb._is_exam_prep_request(message)


@pytest.mark.parametrize("message", [
    "Explique-moi les dérivées",
    "Je veux réviser les fractions",
    "Tu as des annales de maths ?",
    "Fais-moi un plan de dissertation",
    "Bonjour",
    "",
])
def test_autres_demandes_ignorees(message):
    assert not cb._is_exam_prep_request(message)


def test_mot_de_l_examen_pour_chercher_les_annales():
    assert cb._exam_keyword("BAC C 2027") == "BAC"
    assert cb._exam_keyword("Concours d'entrée ENSP") == "ENSP"
    assert cb._exam_keyword("Probatoire") == "Probatoire"
    assert cb._exam_keyword(None) is None and cb._exam_keyword("2027") is None


# ── consigne ────────────────────────────────────────────────────────────────

def _plan(**kw):
    base = {
        "exam_type": "BAC C", "exam_date": date(2027, 6, 14), "days_left": 195, "hours_per_day": 2.5,
        "due": 4, "done_of_due": 3,
        "upcoming": [{"date": "2026-12-01", "focus_area": "Mathématiques", "activity_type": "adaptive_quiz"}],
    }
    base.update(kw)
    return base


def test_consigne_avec_plan_du_coach_et_annales():
    block = cb._exam_prep_block({"level": "Terminale", "series": "C", "plan": _plan(),
                                 "annales": ["Maths BAC C 2024 (BAC, Terminale, 2024)"]})
    assert "Classe et série : Terminale, C" in block
    assert "Plan du Coach d'examen : BAC C le 14/06/2027 (dans 195 jours), 2.5 h par jour" in block
    assert "Séances déjà prévues : 3 faite(s) sur 4" in block
    assert "2026-12-01 : Mathématiques (quiz adaptatif)" in block
    assert "  - Maths BAC C 2024 (BAC, Terminale, 2024)" in block
    assert "appuie-toi sur lui" in block and "UNIQUEMENT dans la liste" in block


def test_consigne_sans_plan_examen_du_profil_et_aucune_annale():
    block = cb._exam_prep_block({"target_exam": "BEPC", "plan": None, "annales": []})
    assert "Examen visé (profil) : BEPC, date inconnue, pas de plan dans le Coach d'examen" in block
    assert "aucune trouvée" in block
    assert "plan dans le Coach d'examen de WinPlus (menu Coach d'examen" in block


def test_consigne_examen_inconnu_et_date_du_jour():
    assert "Examen visé : inconnu" in cb._exam_prep_block({})
    assert "(aujourd'hui)" in cb._exam_prep_block({"plan": _plan(days_left=0, due=0, upcoming=[])})
    assert "(dans 1 jour)" in cb._exam_prep_block({"plan": _plan(days_left=1)})


# ── chargement ──────────────────────────────────────────────────────────────

class _Query:
    def __init__(self, rows):
        self.rows = rows

    def __getattr__(self, name):  # filter, join, order_by, limit… renvoient la même requête
        return lambda *a, **k: self

    def first(self):
        return self.rows[0] if self.rows else None

    def all(self):
        return list(self.rows)


class _Session:
    def __init__(self, by_entity):
        self.by_entity, self.closed = by_entity, False

    def query(self, *entities):
        key = getattr(entities[0], "__name__", None) or getattr(entities[0], "class_", None).__name__
        return _Query(self.by_entity.get(key, []))

    def close(self):
        self.closed = True


def test_chargement_des_donnees_de_l_eleve(monkeypatch):
    plan_json = {"weeks": [{"week": 1, "days": [
        {"day": 1, "date": "2026-11-28", "focus_area": "Maths", "activity_type": "revision"},
        {"day": 2, "date": "2026-11-29", "focus_area": "Repos", "activity_type": "rest"},
        {"day": 3, "date": "2026-11-30", "focus_area": "Physique", "activity_type": "quiz"},
        {"day": 4, "date": "2026-12-01", "focus_area": "Maths", "activity_type": "quiz"},
    ]}]}
    session = _Session({
        "User": [SimpleNamespace(TargetExam=" BAC C ", Level="Terminale", Specialization=None)],
        "ExamCoachPlanNet": [SimpleNamespace(Id=3, ExamType="BAC C", HoursPerDay=2,
                                             ExamDate=datetime(2027, 6, 14, tzinfo=timezone.utc),
                                             PlanJson=plan_json)],
        "ExamCoachDayCompletionNet": [SimpleNamespace(DayNumber=1)],
        "Subject": [SimpleNamespace(Id=1, Title="Maths BAC C 2024", ExamType="BAC", Level="Terminale", Year=2024),
                    SimpleNamespace(Id=1, Title="Maths BAC C 2024", ExamType="BAC", Level="Terminale", Year=2024),
                    SimpleNamespace(Id=2, Title="Physique BAC C 2023", ExamType=None, Level=None, Year=None)],
    })
    monkeypatch.setattr(cb, "Database", lambda: SimpleNamespace(SessionLocal=lambda: session))
    data = cb._load_exam_prep_data(7, today=date(2026, 12, 1))
    assert data["target_exam"] == "BAC C" and data["level"] == "Terminale" and data["series"] is None
    plan = data["plan"]
    assert plan["days_left"] == 195 and plan["hours_per_day"] == 2.0
    assert (plan["due"], plan["done_of_due"]) == (2, 1)  # le dimanche de repos ne compte pas
    assert [d["day"] for d in plan["upcoming"]] == [4]
    assert data["annales"] == ["Maths BAC C 2024 (BAC, Terminale, 2024)", "Physique BAC C 2023"]
    assert session.closed


def test_chargement_en_echec_renvoie_des_donnees_vides(monkeypatch):
    def boom():
        raise RuntimeError("base arrêtée")
    monkeypatch.setattr(cb, "Database", boom)
    assert cb._load_exam_prep_data(7) == {"target_exam": None, "level": None, "series": None,
                                          "plan": None, "annales": []}


# ── assemblage de la consigne ───────────────────────────────────────────────

@pytest.fixture
def prompt_loaders(monkeypatch):
    calls = {"exam": [], "catalog": 0}
    monkeypatch.setattr(cb, "_load_user_memories", lambda *a, **k: [])
    monkeypatch.setattr(cb, "_load_quiz_mistakes", lambda *a, **k: [])
    monkeypatch.setattr(cb, "_load_performance_history", lambda *a, **k: {})
    monkeypatch.setattr(cb, "_load_teacher_profile_data", lambda *a, **k: {})
    monkeypatch.setattr(cb, "_load_parent_children_data", lambda *a, **k: [])

    def exam(user_id, today=None):
        calls["exam"].append(user_id)
        return {"target_exam": "BEPC", "plan": None, "annales": ["Maths BEPC 2024"]}

    def catalog(limit=40):
        calls["catalog"] += 1
        return "\n[Catalogue]"

    monkeypatch.setattr(cb, "_load_exam_prep_data", exam)
    monkeypatch.setattr(cb, "_load_catalog_block", catalog)
    return calls


def test_eleve_qui_prepare_son_examen_recoit_le_bloc_sans_le_catalogue_general(prompt_loaders):
    prompt, _ = cb._build_prompt_from_request(None, _user(7), "Comment préparer les annales du BEPC ?")
    assert "[Préparation d'examen : données de l'élève]" in prompt and "  - Maths BEPC 2024" in prompt
    assert "[Catalogue]" not in prompt and prompt_loaders == {"exam": [7], "catalog": 0}


def test_ni_parent_ni_professeur_ni_question_ordinaire(prompt_loaders):
    for role in ("parent", "teacher"):
        prompt, _ = cb._build_prompt_from_request(ChatbotContextRequest(), _user(9, role), "Comment préparer le BAC ?")
        assert "[Préparation d'examen" not in prompt
    prompt, _ = cb._build_prompt_from_request(None, _user(7), "Explique-moi les dérivées")
    assert "[Préparation d'examen" not in prompt and prompt_loaders["exam"] == []


def test_avec_une_demande_de_tuteur_les_deux_blocs_sont_ajoutes(prompt_loaders):
    ctx = ChatbotContextRequest(tutor_request={"subject": "Mathématiques", "tutors": []})
    prompt, _ = cb._build_prompt_from_request(ctx, _user(7), "Un tuteur pour préparer mon BEPC ?")
    assert "[Préparation d'examen" in prompt and "Aucun tuteur ne correspond" in prompt
