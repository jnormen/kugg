"""Syntax-based cohesion leads per class fragment or module, never a semantic verdict."""
from functools import lru_cache
import importlib
from pathlib import PurePosixPath

LANGUAGES = {".cs": "c_sharp", ".py": "python", ".js": "javascript", ".mjs": "javascript"}
CLASSES = {"class_declaration", "record_declaration", "struct_declaration", "class_definition"}
METHODS = {"method_declaration", "method_definition", "function_definition", "function_declaration"}
CALLS = {"invocation_expression", "call_expression", "call"}


@lru_cache(maxsize=None)
def parser(language):
    from tree_sitter import Language, Parser
    grammar = importlib.import_module("tree_sitter_" + language)
    return Parser(Language(grammar.language()))


def walk(root):
    pending = [root]
    while pending:
        node = pending.pop()
        yield node
        pending.extend(reversed(node.named_children))


def name(node):
    return node.text.decode("utf-8") if node else ""


def members(body):
    for node in body.named_children:
        if node.type == "export_statement":
            node = node.child_by_field_name("declaration")
            if node is None:  # Re-export without a local declaration.
                continue
        if node.type == "decorated_definition":
            node = node.child_by_field_name("definition")
        if node.type in METHODS and node.child_by_field_name("body"):
            yield name(node.child_by_field_name("name")), node
        if node.type in {"lexical_declaration", "variable_declaration"}:
            for var in node.named_children:
                value = var.child_by_field_name("value")
                if value and value.type in {"arrow_function", "function_expression"}:
                    yield name(var.child_by_field_name("name")), value


def state_names(body):
    # C# commonly uses bare field and property names. Local shadowing remains ambiguous.
    for node in body.named_children:
        if node.type == "field_declaration":
            for child in walk(node):
                if child.type == "variable_declarator":
                    yield name(child.child_by_field_name("name"))
        if node.type == "property_declaration":
            yield name(node.child_by_field_name("name"))


def member_reference(node):
    receiver = node.child_by_field_name("object") or node.child_by_field_name("expression")
    if not receiver or receiver.type not in {"identifier", "this", "this_expression"} or name(receiver) not in {"self", "this"}:
        return
    key = node.child_by_field_name("attribute") or node.child_by_field_name("property") or node.child_by_field_name("name")
    if key:
        called = node.parent.type in CALLS and node.parent.child_by_field_name("function") == node
        yield ("method" if called else "state"), name(key)


def references(method, state):
    for node in walk(method.child_by_field_name("body")):
        if node.type == "identifier" and name(node) in state:
            yield "state", name(node)
        if node.type in CALLS:
            target = node.child_by_field_name("function")
            if target and target.type == "identifier":
                yield "method", name(target)
        if node.type in {"member_expression", "member_access_expression", "attribute"}:
            yield from member_reference(node)


def components(items, state):
    # Join methods calling one another or using the same state. Shared external
    # library calls do not link two methods.
    parent = list(range(len(items)))
    methods = {label: i for i, (label, _) in enumerate(items)}
    fields = {}

    def root(i):
        while parent[i] != i:
            parent[i] = parent[parent[i]]
            i = parent[i]
        return i

    for i, (_, method) in enumerate(items):
        for kind, token in references(method, state):
            target = methods.get(token) if kind == "method" else fields.setdefault(token, i)
            if target is not None:
                parent[root(i)] = root(target)
    return len({root(i) for i in range(len(items))})


def measure(path, content):
    language = LANGUAGES.get(PurePosixPath(path).suffix.lower())
    if not language:
        return None
    try:
        tree = parser(language).parse(content)
    except (ImportError, OSError, TypeError, ValueError, AttributeError):
        return None
    if tree.root_node.has_error:
        return None
    results = []
    for node in walk(tree.root_node):
        if node.type not in CLASSES and node != tree.root_node:
            continue
        body = node.child_by_field_name("body") if node.type in CLASSES else node
        if not body:
            continue
        items = list(members(body))
        if len(items) >= 2:
            results.append(dict(line=node.start_point.row + 1, methods=len(items),
                                components=components(items, set(state_names(body)))))
    return results
